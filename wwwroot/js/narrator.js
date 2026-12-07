// Thin wrapper over the browser's speechSynthesis API, used by Services/NarratorService.cs.
// Long text is split into sentence-sized chunks because browsers cut off long utterances.
// Every call carries a generation number; callbacks from older generations are ignored.
window.raconteurNarrator = (function () {
  var MAX_CHUNK = 160;
  var synth = window.speechSynthesis;
  var dotnet = null;
  var currentGen = -1;
  var keepAlive = []; // hold references so utterances are not garbage collected mid-speech
  var silentTimer = null;

  function supported() {
    return !!synth && typeof SpeechSynthesisUtterance !== "undefined";
  }

  function clearSilent() {
    if (silentTimer !== null) {
      clearTimeout(silentTimer);
      silentTimer = null;
    }
  }

  function notify(method) {
    if (!dotnet) return;
    dotnet.invokeMethodAsync.apply(dotnet, arguments).catch(function () {});
  }

  function loadVoices() {
    return new Promise(function (resolve) {
      var list = synth.getVoices();
      if (list && list.length) { resolve(list); return; }
      var done = false;
      function finish() {
        if (done) return;
        done = true;
        synth.removeEventListener("voiceschanged", finish);
        resolve(synth.getVoices() || []);
      }
      synth.addEventListener("voiceschanged", finish);
      setTimeout(finish, 1500);
    });
  }

  // Splits text into sentence/clause chunks while preserving exact [start, end) offsets into `text`.
  function splitTextWithOffsets(text) {
    var out = [];
    var str = String(text);
    var lineRe = /[^\n]+/g;
    var lineMatch;
    while ((lineMatch = lineRe.exec(str)) !== null) {
      var line = lineMatch[0];
      var lineStart = lineMatch.index;
      var sentRe = /[^.!?…]+(?:[.!?…]+["')\]]*)?\s*/g;
      var sentMatch;
      while ((sentMatch = sentRe.exec(line)) !== null) {
        var raw = sentMatch[0];
        var lead = raw.length - raw.replace(/^\s+/, "").length;
        var trimmed = raw.trim();
        if (!trimmed) continue;
        var offset = lineStart + sentMatch.index + lead;
        while (trimmed.length > MAX_CHUNK) {
          var cut = trimmed.lastIndexOf(", ", MAX_CHUNK);
          if (cut < 40) cut = trimmed.lastIndexOf(" ", MAX_CHUNK);
          if (cut < 1) cut = MAX_CHUNK;
          var part = trimmed.slice(0, cut + 1);
          var partTrimmed = part.replace(/\s+$/, "");
          if (partTrimmed) {
            out.push({ text: partTrimmed, start: offset, end: offset + partTrimmed.length });
          }
          var advance = cut + 1;
          var rest = trimmed.slice(advance);
          var restLead = rest.length - rest.replace(/^\s+/, "").length;
          offset += advance + restLead;
          trimmed = rest.trim();
        }
        if (trimmed) {
          out.push({ text: trimmed, start: offset, end: offset + trimmed.length });
        }
      }
    }
    return out;
  }

  // Silent playback loop when muted (volume === 0). Ensures 100% silence even on Linux
  // speech-dispatcher / espeak-ng (which ignores utterance.volume = 0) while still advancing progress.
  function runSilentChunks(gen, chunks, starts, total, first, rate) {
    var idx = first;
    var safeRate = Math.max(0.25, Number(rate) || 1);

    function step() {
      if (gen !== currentGen) return;
      if (idx >= chunks.length) {
        notify("OnEnd", gen);
        return;
      }
      var ch = chunks[idx];
      notify("OnChunkStart", gen, starts[idx] / total, ch.start, ch.end);
      var words = ch.text.split(/\s+/).filter(Boolean).length;
      var ms = Math.max(400, Math.round((words * 400) / safeRate));
      idx++;
      silentTimer = setTimeout(step, ms);
    }

    step();
  }

  return {
    init: function (ref) {
      dotnet = ref;
      return supported();
    },

    getVoices: function () {
      if (!supported()) return Promise.resolve([]);
      return loadVoices().then(function (list) {
        return list.map(function (v) { return { voiceUri: v.voiceURI, name: v.name, lang: v.lang }; });
      });
    },

    // Speaks `text` starting at `fraction` (0..1) of its characters. Reports each chunk start and the end.
    speak: async function (gen, text, rate, volume, voiceUri, fraction) {
      if (!supported()) throw new Error("unsupported");
      currentGen = gen;
      clearSilent();

      var wasBusy = synth.speaking || synth.pending;
      synth.cancel();
      synth.resume(); // a cancel after pause() can leave the engine paused

      // Brief settle after cancel prevents Windows Chrome/Edge from dropping the next utterance.
      if (wasBusy) {
        await new Promise(function (r) { setTimeout(r, 30); });
        if (gen !== currentGen) return;
      }

      var chunks = splitTextWithOffsets(text);
      if (!chunks.length) { notify("OnEnd", gen); return; }

      var total = 0, starts = [];
      chunks.forEach(function (c) { starts.push(total); total += c.text.length; });
      var first = 0;
      for (var k = 0; k < chunks.length; k++) if (starts[k] / total <= fraction) first = k;

      var vol = typeof volume === "number" && isFinite(volume) ? Math.max(0, Math.min(1, volume)) : 1;
      if (vol <= 0.001) {
        keepAlive = [];
        runSilentChunks(gen, chunks, starts, total, first, rate);
        return;
      }

      var voice = null;
      if (voiceUri) {
        var voices = await loadVoices();
        voice = voices.find(function (v) { return v.voiceURI === voiceUri; }) || null;
      }
      if (gen !== currentGen) return; // replaced while loading voices

      keepAlive = [];
      for (let i = first; i < chunks.length; i++) {
        let ch = chunks[i];
        var u = new SpeechSynthesisUtterance(ch.text);
        u.rate = rate;
        u.volume = vol;
        if (voice) { u.voice = voice; u.lang = voice.lang; }
        u.onstart = function () { if (gen === currentGen) notify("OnChunkStart", gen, starts[i] / total, ch.start, ch.end); };
        u.onend = function () { if (gen === currentGen && i === chunks.length - 1) notify("OnEnd", gen); };
        u.onerror = function (e) {
          if (gen !== currentGen) return;
          if (e.error === "interrupted" || e.error === "canceled") return;
          notify("OnError", gen, e.error || "error");
        };
        keepAlive.push(u);
        synth.speak(u);
      }
    },

    pause: function () {
      clearSilent();
      if (supported()) synth.pause();
    },
    resume: function () { if (supported()) synth.resume(); },
    cancel: function () {
      currentGen = -1;
      clearSilent();
      keepAlive = [];
      if (supported()) { synth.cancel(); synth.resume(); }
    }
  };
})();

// Thin wrapper over the browser's speechSynthesis API, used by Services/NarratorService.cs.
// Long text is split into sentence-sized chunks because browsers cut off long utterances.
// Every call carries a generation number; callbacks from older generations are ignored.
window.raconteurNarrator = (function () {
  var MAX_CHUNK = 160;
  var synth = window.speechSynthesis;
  var dotnet = null;
  var currentGen = -1;
  var keepAlive = []; // hold references so utterances are not garbage collected mid-speech

  function supported() {
    return !!synth && typeof SpeechSynthesisUtterance !== "undefined";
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

  function splitText(text) {
    var out = [];
    String(text).split(/\n+/).forEach(function (para) {
      var sentences = para.replace(/\s+/g, " ").trim().match(/[^.!?…]+(?:[.!?…]+["')\]]*)?\s*/g) || [];
      sentences.forEach(function (s) {
        s = s.trim();
        while (s.length > MAX_CHUNK) {
          var cut = s.lastIndexOf(", ", MAX_CHUNK);
          if (cut < 40) cut = s.lastIndexOf(" ", MAX_CHUNK);
          if (cut < 1) cut = MAX_CHUNK;
          out.push(s.slice(0, cut + 1).trim());
          s = s.slice(cut + 1).trim();
        }
        if (s) out.push(s);
      });
    });
    return out;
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
    speak: async function (gen, text, rate, voiceUri, fraction) {
      if (!supported()) throw new Error("unsupported");
      currentGen = gen;
      synth.cancel();
      synth.resume(); // a cancel after pause() can leave the engine paused

      var chunks = splitText(text);
      if (!chunks.length) { notify("OnEnd", gen); return; }

      var total = 0, starts = [];
      chunks.forEach(function (c) { starts.push(total); total += c.length; });
      var first = 0;
      for (var k = 0; k < chunks.length; k++) if (starts[k] / total <= fraction) first = k;

      var voice = null;
      if (voiceUri) {
        var voices = await loadVoices();
        voice = voices.find(function (v) { return v.voiceURI === voiceUri; }) || null;
      }
      if (gen !== currentGen) return; // replaced while loading voices

      keepAlive = [];
      for (let i = first; i < chunks.length; i++) {
        var u = new SpeechSynthesisUtterance(chunks[i]);
        u.rate = rate;
        if (voice) { u.voice = voice; u.lang = voice.lang; }
        u.onstart = function () { if (gen === currentGen) notify("OnChunkStart", gen, starts[i] / total); };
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

    pause: function () { if (supported()) synth.pause(); },
    resume: function () { if (supported()) synth.resume(); },
    cancel: function () {
      currentGen = -1;
      keepAlive = [];
      if (supported()) { synth.cancel(); synth.resume(); }
    }
  };
})();

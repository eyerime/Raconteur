// Small DOM and storage helpers called from C# (see Services/IDomInterop.cs).
window.raconteur = {
  scrollIntoView: function (id) {
    var el = document.getElementById(id);
    if (el) el.scrollIntoView({ block: "center", behavior: "smooth" });
  },
  scrollIntoViewIfNeeded: function (id) {
    var el = document.getElementById(id);
    if (!el) return;
    var parent = el.closest("main");
    if (!parent) {
      el.scrollIntoView({ block: "nearest", behavior: "smooth" });
      return;
    }
    var rect = el.getBoundingClientRect();
    var pRect = parent.getBoundingClientRect();
    if (rect.top < pRect.top + 48 || rect.bottom > pRect.bottom - 48) {
      el.scrollIntoView({ block: "center", behavior: "smooth" });
    }
  },
  getStorage: function (key) {
    try { return window.localStorage.getItem(key); }
    catch (_) { return null; }
  },
  setStorage: function (key, value) {
    try { window.localStorage.setItem(key, value); }
    catch (_) {}
  },
  removeStorage: function (key) {
    try { window.localStorage.removeItem(key); }
    catch (_) {}
  }
};

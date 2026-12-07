// Small DOM and storage helpers called from C# (see Services/IDomInterop.cs).
window.raconteur = {
  scrollIntoView: function (id) {
    var el = document.getElementById(id);
    if (el) el.scrollIntoView({ block: "center", behavior: "smooth" });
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

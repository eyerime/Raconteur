// Small DOM helpers called from C# (see Services/DomInterop.cs).
window.raconteur = {
  scrollIntoView: function (id) {
    var el = document.getElementById(id);
    if (el) el.scrollIntoView({ block: "center", behavior: "smooth" });
  }
};

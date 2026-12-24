(function () {
  if (window.keaReverseConversations) {
    window.keaReverseConversations.set(window.__keaReverseConversations === true);
    return;
  }

  const STYLE_ID = "kea-reverse-conversation";
  const CSS = [
    ".nH[role=list] { display: flex; flex-direction: column-reverse; }",
    ".nH[role=list] > div[role=listitem]:last-child .afm { border-top: none; }",
    ".nH[role=list] > div[role=listitem]:nth-last-child(2) > .Bk > .G3.G2 { border-top: 1px solid rgba(100,121,143,0.122); }",
    ".nH[role=list] > div[role=listitem]:nth-child(2) > .Bk > .G3.G2 { border-bottom: 1px solid rgba(100,121,143,0.122); }",
    ".nH [role=list] { display: flex; flex-direction: column-reverse; }",
    ".nH [role=list] > div[role=listitem]:last-child .afm { border-top: none; }",
    ".nH [role=list] > div[role=listitem]:nth-last-child(2) > .Bk > .G3.G2 { border-top: 1px solid rgba(100,121,143,0.122); }",
    ".nH [role=list] > div[role=listitem]:nth-child(2) > .Bk > .G3.G2 { border-bottom: 1px solid rgba(100,121,143,0.122); }",
    "@media print {",
    "  .nH[role=list], .nH [role=list] { display: block; flex-direction: column; }",
    "  .nH[role=list] > div[role=listitem]:last-child .afm,",
    "  .nH [role=list] > div[role=listitem]:last-child .afm { border-top: revert; }",
    "  .nH[role=list] > div[role=listitem]:nth-last-child(2) > .Bk > .G3.G2,",
    "  .nH[role=list] > div[role=listitem]:nth-child(2) > .Bk > .G3.G2,",
    "  .nH [role=list] > div[role=listitem]:nth-last-child(2) > .Bk > .G3.G2,",
    "  .nH [role=list] > div[role=listitem]:nth-child(2) > .Bk > .G3.G2 { border-top: revert; border-bottom: revert; }",
    "}"
  ].join("\n");

  function isMailPage() {
    return location.hostname === "mail.google.com";
  }

  function styleHost() {
    return document.head || document.documentElement;
  }

  function removeStyle() {
    const existing = document.getElementById(STYLE_ID);
    if (existing) {
      existing.remove();
    }
  }

  function apply(enabled) {
    window.__keaReverseConversations = enabled === true;
    if (!window.__keaReverseConversations || !isMailPage()) {
      removeStyle();
      return;
    }

    const host = styleHost();
    if (!host) {
      document.addEventListener("DOMContentLoaded", function onReady() {
        document.removeEventListener("DOMContentLoaded", onReady);
        apply(window.__keaReverseConversations === true);
      });
      return;
    }

    let style = document.getElementById(STYLE_ID);
    if (!style) {
      style = document.createElement("style");
      style.id = STYLE_ID;
      host.appendChild(style);
    }

    style.textContent = CSS;
  }

  window.keaReverseConversations = {
    set: apply,
    isEnabled: function () {
      return window.__keaReverseConversations === true;
    }
  };

  apply(window.__keaReverseConversations === true);
})();

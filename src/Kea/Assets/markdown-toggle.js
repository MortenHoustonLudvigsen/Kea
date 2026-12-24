(function () {
  if (window.keaMarkdown) {
    return;
  }

  const QUOTE_SELECTOR = "blockquote, .gmail_quote, .gmail_extra, .gmail_quote_container";
  const COMPOSE_SELECTOR = [
    'div[aria-label="Message Body"][contenteditable="true"]',
    'div[aria-label="Message Body"][contenteditable="plaintext-only"]',
    'div[g_editable="true"][role="textbox"]',
    'div[role="textbox"][contenteditable="true"]'
  ].join(",");

  const state = new WeakMap();

  function post(message) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(message);
    }
  }

  function isVisible(element) {
    if (!element) {
      return false;
    }
    const style = window.getComputedStyle(element);
    return style.display !== "none" && style.visibility !== "hidden" && element.getClientRects().length > 0;
  }

  function findComposeBody() {
    const active = document.activeElement;
    if (active) {
      const fromActive = active.closest && active.closest(COMPOSE_SELECTOR);
      if (fromActive && isVisible(fromActive)) {
        return fromActive;
      }
    }

    const nodes = Array.from(document.querySelectorAll(COMPOSE_SELECTOR)).filter(isVisible);
    return nodes.length ? nodes[nodes.length - 1] : null;
  }

  function quoteNodes(root) {
    return Array.from(root.querySelectorAll(QUOTE_SELECTOR)).filter(function (node) {
      return !node.parentElement || !node.parentElement.closest(QUOTE_SELECTOR);
    });
  }

  function extractMarkdown(compose) {
    const clone = compose.cloneNode(true);
    quoteNodes(clone).forEach(function (node) {
      node.remove();
    });
    return (clone.innerText || clone.textContent || "").replace(/\u00a0/g, " ").replace(/\n{3,}/g, "\n\n").trimEnd();
  }

  function takeQuotes(compose) {
    return quoteNodes(compose).map(function (node) {
      return node.cloneNode(true);
    });
  }

  function restore(compose) {
    const snapshot = state.get(compose);
    if (!snapshot || !snapshot.converted) {
      return false;
    }

    compose.innerHTML = snapshot.originalHtml;
    snapshot.converted = false;
    compose.dispatchEvent(new Event("input", { bubbles: true }));
    post({ type: "markdown-status", message: "Restored the original Markdown." });
    return true;
  }

  function applyHtml(compose, html) {
    const quotes = takeQuotes(compose);
    compose.innerHTML = html || "";
    quotes.forEach(function (quote) {
      compose.appendChild(quote);
    });
    const snapshot = state.get(compose) || {};
    snapshot.converted = true;
    state.set(compose, snapshot);
    compose.dispatchEvent(new Event("input", { bubbles: true }));
    post({ type: "markdown-status", message: "Converted Markdown to HTML." });
  }

  function toggle() {
    const compose = findComposeBody();
    if (!compose) {
      post({ type: "markdown-status", message: "Open a Gmail compose window, then toggle Markdown." });
      return;
    }

    if (restore(compose)) {
      return;
    }

    const markdown = extractMarkdown(compose);
    if (!markdown.trim()) {
      post({ type: "markdown-status", message: "The compose body is empty." });
      return;
    }

    const requestId = String(Date.now()) + "-" + Math.random().toString(16).slice(2);
    state.set(compose, {
      converted: false,
      originalHtml: compose.innerHTML,
      requestId: requestId
    });

    post({
      type: "markdown-request",
      requestId: requestId,
      markdown: markdown
    });
  }

  function onHostMessage(event) {
    const data = event.data || {};
    if (data.type !== "markdown-apply" && data.type !== "markdown-error") {
      return;
    }

    const compose = findComposeBody();
    if (!compose) {
      return;
    }

    const snapshot = state.get(compose);
    if (!snapshot || snapshot.requestId !== data.requestId) {
      const nodes = Array.from(document.querySelectorAll(COMPOSE_SELECTOR));
      const match = nodes.find(function (node) {
        const item = state.get(node);
        return item && item.requestId === data.requestId;
      });
      if (!match) {
        return;
      }
      if (data.type === "markdown-error") {
        post({ type: "markdown-status", message: data.message || "Markdown conversion failed." });
        return;
      }
      applyHtml(match, data.html);
      return;
    }

    if (data.type === "markdown-error") {
      post({ type: "markdown-status", message: data.message || "Markdown conversion failed." });
      return;
    }

    applyHtml(compose, data.html);
  }

  document.addEventListener("keydown", function (event) {
    if (event.altKey && event.shiftKey && (event.key === "M" || event.key === "m" || event.code === "KeyM")) {
      event.preventDefault();
      event.stopPropagation();
      toggle();
    }
  }, true);

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", onHostMessage);
  }

  window.keaMarkdown = {
    toggle: toggle,
    findComposeBody: findComposeBody
  };
})();

// AWall decoration blocks (BelowIcons layer) drawn inside the wallpaper page itself.
// A desktop child window cannot be transparent (see --test-desktop), so blocks are not windows: every
// wallpaper page (video, PKG scene, HTML) gets this fixed layer on top, and each block is an iframe
// (or an <img>) from https://blocks.awall.local/ or https://userblocks.awall.local/.
// The host calls window.__awallBlocks(list) with positions in device pixels of the display.
(function () {
  if (window.top !== window || window.__awallBlocks) return;
  var root = null, list = [], paused = false;
  function ensure() {
    if (root && root.isConnected) return root;
    root = document.createElement('div');
    root.id = '__awall_blocks';
    root.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;pointer-events:none;z-index:2147483647;overflow:hidden;contain:strict;color-scheme:normal;background:transparent;';
    (document.body || document.documentElement).appendChild(root);
    return root;
  }
  function post(el, p) { try { if (el.contentWindow) el.contentWindow.postMessage({ awall: p ? 'pause' : 'resume' }, '*'); } catch (e) {} }
  function render() {
    if (!document.documentElement) return;
    var r = ensure(), dpr = window.devicePixelRatio || 1, keep = {};
    for (var i = 0; i < list.length; i++) {
      var b = list[i], el = null;
      for (var j = 0; j < r.children.length; j++) if (r.children[j].dataset.key === b.key) { el = r.children[j]; break; }
      if (el && el.dataset.src !== b.src) { el.remove(); el = null; }
      if (!el) {
        el = document.createElement(b.kind === 'image' ? 'img' : 'iframe');
        el.dataset.key = b.key; el.dataset.src = b.src;
        if (el.tagName === 'IFRAME') { el.setAttribute('scrolling', 'no'); el.setAttribute('sandbox', 'allow-scripts'); el.setAttribute('tabindex', '-1'); }
        (function (node) { node.addEventListener('load', function () { node.dataset.loaded = '1'; if (paused) post(node, true); }); node.addEventListener('error', function () { node.dataset.loaded = '1'; }); })(el);
        el.style.cssText = 'position:absolute;border:0;margin:0;padding:0;background:transparent;color-scheme:normal;object-fit:contain;';
        el.src = b.src;
        r.appendChild(el);
      }
      el.style.left = (b.x / dpr) + 'px'; el.style.top = (b.y / dpr) + 'px';
      el.style.width = (b.w / dpr) + 'px'; el.style.height = (b.h / dpr) + 'px';
      keep[b.key] = 1;
    }
    for (var k = r.children.length - 1; k >= 0; k--) if (!keep[r.children[k].dataset.key]) r.children[k].remove();
  }
  window.__awallBlocks = function (l) {
    list = l || [];
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', render, { once: true }); else render();
    return list.length;
  };
  // True once every block finished loading (snapshots wait for it).
  window.__awallBlocksReady = function () {
    if (list.length === 0) return true;
    if (!root) return false;
    var n = 0;
    for (var i = 0; i < root.children.length; i++) if (root.children[i].dataset.loaded === '1') n++;
    return n === list.length && root.children.length === list.length;
  };
  window.__awallBlocksPause = function (p) {
    paused = !!p;
    if (root) for (var i = 0; i < root.children.length; i++) post(root.children[i], paused);
  };
})();

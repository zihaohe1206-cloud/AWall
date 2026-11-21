// AWall decoration blocks (BelowIcons layer) drawn inside the wallpaper page itself.
// A desktop child window cannot be transparent (see --test-desktop), so blocks are not windows: every
// wallpaper page (video, PKG scene, HTML) gets this fixed layer on top, and each block is an iframe
// (or an <img>) from https://blocks.awall.local/ or https://userblocks.awall.local/.
// The host calls window.__awallBlocks(list) with positions in device pixels of the display, and
// window.__awallData(channel, value) for data channels (DataHub): each block only receives the
// channels listed in its awall.json "data"; the wallpaper page itself gets them as "awall:data" events.
// Injected into every frame: inside a block frame it provides window.awall instead (see blockApi).
(function () {
  function sourceOf(name) {
    name = String(name || '').trim();
    if (name.indexOf(':') >= 0) return name;
    var dot = name.indexOf('.');
    return (dot < 0 ? name : name.slice(0, dot)).toLowerCase();
  }

  // ---- Inside a block: awall.on(channel, fn), awall.data, awall.paused.
  if (window.top !== window) {
    var host = location.hostname;
    if ((host !== 'blocks.awall.local' && host !== 'userblocks.awall.local') || window.awall) return;
    var values = {}, subs = {};
    var api = {
      host: 'AWall', paused: false, data: values,
      on: function (channel, fn) {
        var key = sourceOf(channel);
        if (typeof fn !== 'function' || !key) return;
        (subs[key] = subs[key] || []).push(fn);
        if (Object.prototype.hasOwnProperty.call(values, key)) try { fn(values[key]); } catch (e) {}
      }
    };
    function receive(channel, value) {
      values[channel] = value;
      var handlers = subs[channel] || [];
      handlers.forEach(function (fn) { try { fn(value); } catch (err) {} });
      if (channel.indexOf('folder:') === 0 && channel !== 'folder:$selected') receive('folder:$selected', value);
    }
    window.__awallPrivate = receive;
    window.addEventListener('message', function (e) {
      var d = e.data;
      if (e.source !== window.parent || !d) return;
      if (d.awallData && d.awallData.channel) {
        var key = d.awallData.channel;
        values[key] = d.awallData.value;
        var list = subs[key] || [];
        for (var i = 0; i < list.length; i++) try { list[i](d.awallData.value); } catch (err) {}
      } else if (d.awall === 'pause' || d.awall === 'resume') api.paused = d.awall === 'pause';
    });
    try { Object.defineProperty(window, 'awall', { value: api, writable: false, configurable: false }); } catch (e) { window.awall = api; }
    return;
  }

  if (window.__awallBlocks) return;
  var root = null, list = [], paused = false, hidden = false, store = {}, delivered = {};
  window.__awallDataStore = store;
  function ensure() {
    if (root && root.isConnected) return root;
    root = document.createElement('div');
    root.id = '__awall_blocks';
    root.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;pointer-events:none;z-index:2147483647;overflow:hidden;contain:strict;color-scheme:normal;background:transparent;';
    if (hidden) root.style.visibility = 'hidden';
    (document.body || document.documentElement).appendChild(root);
    return root;
  }
  function post(el, p) { try { if (el.contentWindow) el.contentWindow.postMessage({ awall: p ? 'pause' : 'resume' }, '*'); } catch (e) {} }
  function wants(el, channel) {
    var d = el.__awallData || [];
    for (var i = 0; i < d.length; i++) if (sourceOf(d[i]) === channel) return true;
    return false;
  }
  function send(el, channel) {
    if (el.tagName !== 'IFRAME' || !wants(el, channel) || !el.contentWindow) return;
    try {
      el.contentWindow.postMessage({ awallData: { channel: channel, value: store[channel] } }, '*');
      var key = el.dataset.key; delivered[key] = (delivered[key] || 0) + 1;
    } catch (e) {}
  }
  function render() {
    if (!document.documentElement) return;
    var r = ensure(), dpr = window.devicePixelRatio || 1, keep = {};
    for (var i = 0; i < list.length; i++) {
      var b = list[i], el = null;
      for (var j = 0; j < r.children.length; j++) if (r.children[j].dataset.key === b.key) { el = r.children[j]; break; }
      var channels = JSON.stringify(b.data || []);
      if (el && (el.dataset.src !== b.src || el.dataset.channels !== channels)) { el.remove(); el = null; }
      if (!el) {
        el = document.createElement(b.kind === 'image' ? 'img' : 'iframe');
        el.dataset.key = b.key; el.dataset.src = b.src; el.dataset.channels = channels;
        if (el.tagName === 'IFRAME') { el.setAttribute('scrolling', 'no'); el.setAttribute('sandbox', 'allow-scripts'); el.setAttribute('tabindex', '-1'); }
        (function (node) {
          node.addEventListener('load', function () {
            node.dataset.loaded = '1';
            for (var c in store) send(node, c);
            if (paused) post(node, true);
          });
          node.addEventListener('error', function () { node.dataset.loaded = '1'; });
        })(el);
        el.style.cssText = 'position:absolute;border:0;margin:0;padding:0;background:transparent;color-scheme:normal;object-fit:contain;';
        el.src = b.src;
        r.appendChild(el);
      }
      el.__awallData = b.data || [];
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
  window.__awallData = function (channel, value) {
    store[channel] = value;
    if (root) for (var i = 0; i < root.children.length; i++) if (root.children[i].dataset.loaded === '1') send(root.children[i], channel);
    try { window.dispatchEvent(new CustomEvent('awall:data', { detail: { channel: channel, value: value } })); } catch (e) {}
    return true;
  };
  // Messages delivered per block key (self-test).
  window.__awallDataDelivered = function () { return delivered; };
  // True once every block finished loading (snapshots wait for it).
  window.__awallBlocksReady = function () {
    if (list.length === 0) return true;
    if (!root) return false;
    var n = 0;
    for (var i = 0; i < root.children.length; i++) if (root.children[i].dataset.loaded === '1') n++;
    return n === list.length && root.children.length === list.length;
  };
  // The Windows page hides the blocks without unloading them, so coming back is instant.
  window.__awallBlocksHidden = function (h) {
    hidden = !!h;
    if (root) {
      root.style.visibility = hidden ? 'hidden' : '';
      for (var i = 0; i < root.children.length; i++) post(root.children[i], hidden || paused);
    }
    return hidden;
  };
  window.__awallBlocksPause = function (p) {
    paused = !!p;
    if (root) for (var i = 0; i < root.children.length; i++) post(root.children[i], paused);
  };
})();

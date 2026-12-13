/* KwickWrapped - the home-screen button inside Jellyfin's own web app.
   Loaded only when "Show The Button" is on in the plugin's settings.

   It waits until a member is signed in, asks the plugin whether that member has a Wrapped,
   and if so shows one small button on the home screen. Pressing it opens the Wrapped over
   the top of Jellyfin (same sign-in, nothing leaves the app). The x does not take it away:
   it makes the button small, and the small one stays in the corner of the home screen, so
   a member can always come back to their Wrapped.

   It touches nothing of Jellyfin's own layout: no menus are edited, so a Jellyfin update
   that moves things around cannot break it. */
(function () {
  'use strict';
  if (window.__kwickWrapped) return;
  window.__kwickWrapped = true;

  var src = (document.currentScript && document.currentScript.src) || '';
  var root = src.replace(/KwickWrapped\/Web\/inject\.js.*$/i, '');   // the server's own address, base path included
  if (!root) return;

  var checkedFor = null;      // the user id we last asked about
  var ready = null;           // { year } once we know this member has a Wrapped
  var pill = null, overlay = null;

  function api() {
    try {
      var a = window.ApiClient;
      if (a && typeof a.accessToken === 'function' && typeof a.getCurrentUserId === 'function') {
        var t = a.accessToken(), u = a.getCurrentUserId();
        if (t && u) return { token: t, user: u };
      }
    } catch (e) { /* not signed in yet */ }
    return null;
  }
  function onHome() {
    var h = (location.hash || '').toLowerCase();
    return h === '' || h === '#' || h === '#/' || /^#!?\/?home(\.html)?(\?|$)/.test(h);
  }
  function hiddenKey(user) { return 'kww-hide-' + (ready ? ready.year : '') + '-' + user; }
  function isHidden(user) { try { return localStorage.getItem(hiddenKey(user)) === '1'; } catch (e) { return false; } }

  function css() {
    if (document.getElementById('kww-inject-css')) return;
    var s = document.createElement('style');
    s.id = 'kww-inject-css';
    s.textContent =
      // The button wears the KwickWrapped banner's own colours, so it catches the eye:
      // near-black face, yellow border, blue hard shadow, the two chevrons.
      '.kwwi-pill{position:fixed;z-index:9000;right:16px;bottom:calc(16px + env(safe-area-inset-bottom,0px));display:flex;align-items:stretch;' +
      'font:700 15px "Outfit","Segoe UI",Roboto,Helvetica,Arial,sans-serif;border:2px solid #fec61c;border-radius:8px;background:#121113;box-shadow:4px 4px 0 #0869fc;overflow:hidden;' +
      'transition:transform .12s ease;animation:kwwiIn .45s cubic-bezier(.2,.9,.3,1.25) both,kwwiNudge 2.8s ease-in-out 1.2s 3;}' +
      '.kwwi-pill:hover{transform:translate(-1px,-1px);}' +
      '.kwwi-pill button{all:unset;cursor:pointer;color:#fbfbfb;padding:12px 16px;}' +
      '.kwwi-pill .kwwi-go{display:flex;align-items:center;gap:10px;}' +
      '.kwwi-pill .kwwi-go svg{flex:0 0 auto;width:30px;height:22px;display:block;}' +
      '.kwwi-pill .kwwi-go b{color:#fec61c;font-weight:900;}' +
      '.kwwi-pill .kwwi-x{border-left:2px solid #3b393d;color:#b5b2b8;padding:12px 13px;}' +
      '.kwwi-pill .kwwi-x:hover{color:#fbfbfb;}' +
      '.kwwi-pill button:focus-visible{outline:2px solid #fbfbfb;outline-offset:-3px;}' +
      '.kwwi-pill.is-small{font-size:13px;border-radius:6px;box-shadow:3px 3px 0 #0869fc;animation:kwwiIn .3s ease both;}' +
      '.kwwi-pill.is-small button{padding:7px 11px;}' +
      '.kwwi-pill.is-small .kwwi-go{gap:7px;}' +
      '.kwwi-pill.is-small .kwwi-go svg{width:22px;height:16px;}' +
      '.kwwi-pill.is-small .kwwi-go b{color:#fbfbfb;font-weight:800;}' +
      '@keyframes kwwiIn{from{opacity:0;transform:translateY(14px);}to{opacity:1;transform:none;}}' +
      '@keyframes kwwiNudge{0%,100%{box-shadow:4px 4px 0 #0869fc,0 0 0 0 rgba(254,198,28,0);}50%{box-shadow:4px 4px 0 #0869fc,0 0 0 7px rgba(254,198,28,.3);}}' +
      // The Wrapped opens ON TOP of Jellyfin: the page behind stays where it was, blurred and
      // dimmed, so nobody feels they have left. Where a browser cannot blur, it is dimmed more.
      '.kwwi-over{position:fixed;z-index:9500;inset:0;background:rgba(12,11,13,.9);animation:kwwiFade .22s ease both;}' +
      '@supports ((backdrop-filter:blur(2px)) or (-webkit-backdrop-filter:blur(2px))){.kwwi-over{background:rgba(12,11,13,.5);' +
      '-webkit-backdrop-filter:blur(18px) saturate(1.15);backdrop-filter:blur(18px) saturate(1.15);}}' +
      '@keyframes kwwiFade{from{opacity:0;}to{opacity:1;}}' +
      '.kwwi-bar{position:absolute;z-index:2;top:8px;right:10px;}' +
      '.kwwi-bar button{all:unset;cursor:pointer;font:700 14px "Outfit","Segoe UI",Roboto,Helvetica,Arial,sans-serif;color:#fbfbfb;padding:8px 14px;border:2px solid #fec61c;border-radius:5px;background:#121113;box-shadow:2px 2px 0 #0869fc;}' +
      '.kwwi-bar button:focus-visible{outline:2px solid #fbfbfb;outline-offset:2px;}' +
      // See-through, and told it is a dark page like the one inside it (a browser paints a solid
      // sheet behind a frame whose light or dark setting differs from its page's).
      '.kwwi-over iframe{position:absolute;inset:0;width:100%;height:100%;border:0;background:transparent;color-scheme:dark;}' +
      '@media (max-width:560px){.kwwi-pill{right:10px;left:10px;justify-content:space-between;font-size:14px;}' +
      '.kwwi-pill .kwwi-go{flex:1 1 auto;padding:12px;gap:8px;}.kwwi-pill .kwwi-go svg{width:26px;height:19px;}' +
      '.kwwi-pill.is-small{left:auto;font-size:13px;}.kwwi-pill.is-small .kwwi-go{padding:7px 11px;gap:7px;}.kwwi-pill.is-small .kwwi-go svg{width:22px;height:16px;}}' +
      '@media (prefers-reduced-motion:reduce){.kwwi-pill,.kwwi-pill.is-small,.kwwi-over{animation:none;transition:none;}}';
    document.head.appendChild(s);
  }

  // The two chevrons from the KwickWrapped banner: blue, then yellow.
  function mark() {
    var ns = 'http://www.w3.org/2000/svg';
    var s = document.createElementNS(ns, 'svg');
    s.setAttribute('viewBox', '0 0 33 24');
    s.setAttribute('aria-hidden', 'true');
    s.setAttribute('focusable', 'false');
    [['M14 3.5 5 12l9 8.5', '#0869fc'], ['M28 3.5 19 12l9 8.5', '#fec61c']].forEach(function (p) {
      var path = document.createElementNS(ns, 'path');
      path.setAttribute('d', p[0]);
      path.setAttribute('fill', 'none');
      path.setAttribute('stroke', p[1]);
      path.setAttribute('stroke-width', '5.5');
      path.setAttribute('stroke-linecap', 'round');
      path.setAttribute('stroke-linejoin', 'round');
      s.appendChild(path);
    });
    return s;
  }

  function close() {
    if (overlay) { overlay.remove(); overlay = null; }
    document.removeEventListener('keydown', onKey, true);
    window.removeEventListener('message', onMessage);
    draw();
  }
  function onKey(e) { if (e.key === 'Escape') { e.stopPropagation(); close(); } }
  // The page inside asks to be closed (a click on the blurred part around the cards, or Escape
  // while it has the keyboard). Only our own page, on this same server, is listened to.
  function onMessage(e) {
    var frame = overlay && overlay.querySelector('iframe');
    if (frame && e.origin === location.origin && e.source === frame.contentWindow && e.data && e.data.kww === 'close') close();
  }
  function open() {
    if (overlay) return;
    css();
    overlay = document.createElement('div');
    overlay.className = 'kwwi-over';
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-label', 'KwickWrapped');
    var bar = document.createElement('div');
    bar.className = 'kwwi-bar';
    var x = document.createElement('button');
    x.type = 'button';
    x.textContent = 'Close';
    x.addEventListener('click', close);
    bar.appendChild(x);
    var frame = document.createElement('iframe');
    frame.title = 'KwickWrapped';
    frame.src = root + 'KwickWrapped/Web/?embed=1';
    frame.setAttribute('allowtransparency', 'true');
    overlay.appendChild(frame);
    overlay.appendChild(bar);
    document.body.appendChild(overlay);
    document.addEventListener('keydown', onKey, true);
    window.addEventListener('message', onMessage);
    if (pill) { pill.remove(); pill = null; }
    x.focus();
  }

  function draw() {
    var who = api();
    var want = !!(ready && who && !overlay && onHome());
    if (!want) { if (pill) { pill.remove(); pill = null; } return; }
    // Two sizes: the full button, and the small one a member gets after pressing the x.
    var small = isHidden(who.user);
    if (pill && pill.getAttribute('data-small') === (small ? '1' : '0')) return;
    if (pill) { pill.remove(); pill = null; }
    css();
    pill = document.createElement('div');
    pill.className = 'kwwi-pill' + (small ? ' is-small' : '');
    pill.setAttribute('data-small', small ? '1' : '0');
    var go = document.createElement('button');
    go.type = 'button';
    go.className = 'kwwi-go';
    var b = document.createElement('b'), label = document.createElement('span');
    if (small) {
      b.textContent = 'KwickWrapped';
      label.appendChild(b);
      go.title = 'Your KwickWrapped ' + ready.year;
      go.setAttribute('aria-label', 'Open Your KwickWrapped ' + ready.year);
    } else {
      label.appendChild(document.createTextNode('Your '));
      b.textContent = 'KwickWrapped ' + ready.year;
      label.appendChild(b);
      label.appendChild(document.createTextNode(' Is Ready'));
    }
    go.appendChild(mark());
    go.appendChild(label);
    go.addEventListener('click', open);
    pill.appendChild(go);
    if (!small) {
      var hide = document.createElement('button');
      hide.type = 'button';
      hide.className = 'kwwi-x';
      hide.textContent = '×';
      hide.setAttribute('aria-label', 'Make This Button Smaller');
      hide.title = 'Make This Button Smaller';
      hide.addEventListener('click', function () {
        try { localStorage.setItem(hiddenKey(who.user), '1'); } catch (e) { /* private mode: the full button comes back next visit */ }
        draw();
      });
      pill.appendChild(hide);
    }
    document.body.appendChild(pill);
  }

  function check() {
    var who = api();
    if (!who) { checkedFor = null; ready = null; draw(); return; }
    if (checkedFor === who.user) { draw(); return; }
    checkedFor = who.user;
    ready = null;
    fetch(root + 'KwickWrapped/Me', { headers: { Authorization: 'MediaBrowser Token="' + who.token + '"' }, cache: 'no-store' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (d) { if (d && d.me && checkedFor === who.user) { ready = { year: d.year }; draw(); } })
      .catch(function () { /* no button this visit */ });
  }

  window.addEventListener('hashchange', draw);
  setInterval(check, 2500);
  check();
})();

/* KwickWrapped - the cards.
   ONE copy of this file feeds every home: the Jellyfin plugin and any site that shows the cards.
   Edit it here (web/) and run tool/stage.py to copy it out.

   Use:  KwickWrapped.mount(element, data, options)
     data    = { year, server, through, community, me }   (what tool/compute.py writes for one account)
     options = { brand, site, imageBase, dark, header }

   Every title on screen is written with textContent, never as HTML. */
(function () {
  'use strict';

  var VERSION = '1.1.0';
  var MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
  var DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
  var ACC = { green: '#22a04a', blue: '#2f7de1', purple: '#8b5cf6', orange: '#e07b1a', pink: '#e0457b', teal: '#0f9d94', gold: '#c99a06', red: '#d64545' };
  var calm = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  // ------------------------------------------------------------ small helpers
  function el(tag, cls, text) {
    var n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text !== undefined && text !== null) n.textContent = String(text);
    return n;
  }
  function whole(n) { return Math.round(n).toLocaleString('en-US'); }
  function hrs(h) { return h >= 100 ? whole(h) : String(Math.round(h * 10) / 10); }
  function plural(n, one, many) { return whole(n) + ' ' + (n === 1 ? one : many); }
  // Where a member stands by hours watched: their place (the ten biggest watchers only) OR a
  // percentage (the rest of the top half). Never both, and never how many members there are.
  function standing(me) {
    var rank = me && me.rank > 0 && me.rank <= 10 ? me.rank : 0;
    var pct = !rank && me && me.top_pct > 0 && me.top_pct <= 50 ? me.top_pct : 0;
    return { rank: rank, pct: pct };
  }
  function day(iso, long) {
    var p = String(iso || '').split('-');
    if (p.length !== 3) return '';
    var d = new Date(Date.UTC(+p[0], +p[1] - 1, +p[2]));
    return d.toLocaleDateString('en-US', long ? { weekday: 'long', month: 'long', day: 'numeric', timeZone: 'UTC' } : { month: 'long', day: 'numeric', timeZone: 'UTC' });
  }
  function clock(h) { return (h % 12 === 0 ? 12 : h % 12) + ' ' + (h < 12 ? 'AM' : 'PM'); }

  /** <p> built from plain text, with **bold** marks. Nothing is ever parsed as HTML. */
  function para(text, cls) {
    var p = el('p', cls || 'kww-p');
    String(text).split('**').forEach(function (part, i) {
      if (!part) return;
      p.appendChild(i % 2 ? el('b', '', part) : document.createTextNode(part));
    });
    return p;
  }
  function kicker(text) { return el('div', 'kww-kicker', text); }
  function heading(text, big) { return el('h2', 'kww-h' + (big ? ' is-big' : ''), text); }

  /** A big number that counts up when its card appears. */
  function number(value, opts) {
    opts = opts || {};
    var n = el('p', 'kww-num' + (opts.mid ? ' is-mid' : ''));
    var span = el('span', '', (opts.before || '') + '0');
    n.appendChild(span);
    if (opts.after) n.appendChild(el('small', '', opts.after));
    n._count = { node: span, to: value, decimals: opts.decimals || 0, before: opts.before || '' };
    return n;
  }
  function runCounts(root) {
    Array.prototype.forEach.call(root.querySelectorAll('.kww-num'), function (n) {
      var c = n._count;
      if (!c) return;
      var show = function (v) {
        c.node.textContent = c.before + (c.decimals ? (Math.round(v * 10) / 10).toFixed(v >= 100 ? 0 : 1) : whole(v));
      };
      if (calm) { show(c.to); return; }
      var t0 = null, dur = 900;
      var step = function (t) {
        if (t0 === null) t0 = t;
        var k = Math.min(1, (t - t0) / dur);
        show(c.to * (1 - Math.pow(1 - k, 3)));
        if (k < 1 && n.isConnected) requestAnimationFrame(step); else show(c.to);
      };
      requestAnimationFrame(step);
    });
  }

  function tiles(items, two) {
    var wrap = el('div', 'kww-tiles' + (two ? ' is-two' : ''));
    items.forEach(function (it) {
      var t = el('div', 'kww-tile' + (it.text ? ' is-text' : ''));
      t.appendChild(el('b', '', it.value));
      t.appendChild(el('span', '', it.label));
      wrap.appendChild(t);
    });
    return wrap;
  }

  function bars(values, labels, topIndex, cls) {
    var max = Math.max.apply(null, values.concat([0.0001]));
    var chart = el('div', 'kww-chart' + (cls ? ' ' + cls : ''));
    values.forEach(function (v, i) {
      var b = el('div', 'kww-bar' + (i === topIndex ? ' is-top' : ''));
      var fill = el('i');
      fill.style.setProperty('--h', String(Math.round(v / max * 100)));
      fill.style.setProperty('--i', String(i));
      b.appendChild(fill);
      b.appendChild(el('em', '', labels[i] || ''));
      chart.appendChild(b);
    });
    return chart;
  }

  // ------------------------------------------------------------ the cards
  function build(data, opts) {
    var me = data.me, year = data.year, com = data.community || {}, stand = standing(me);
    var cards = [];
    var art = function (path, title, cls, w, h) {
      var box = el('div', cls);
      var blank = function () { box.classList.add('is-blank'); box.setAttribute('data-letter', (title || '?').trim().charAt(0).toUpperCase()); };
      if (!path) { blank(); return box; }
      var img = el('img');
      img.alt = '';
      img.decoding = 'async';
      img.onerror = function () { if (img.parentNode) img.parentNode.removeChild(img); blank(); };
      img.src = opts.image(path, w, h);
      box.appendChild(img);
      return box;
    };
    var list = function (rows) {
      var ul = el('ul', 'kww-list');
      rows.forEach(function (r, i) {
        var li = el('li', 'kww-row');
        li.appendChild(el('div', 'kww-rank', i + 1));
        li.appendChild(art(r.img, r.title, 'kww-art', 120, 180));
        var main = el('div', 'kww-row-main');
        main.appendChild(el('b', '', r.title));
        main.appendChild(el('span', '', r.sub));
        li.appendChild(main);
        ul.appendChild(li);
      });
      return ul;
    };
    var card = function (id, label, accent, word, nodes, center) {
      cards.push({ id: id, label: label, accent: ACC[accent], word: word, nodes: nodes, center: !!center });
    };

    // 1. the opening
    var partial = me.through && me.through < year + '-12-31';
    card('intro', 'Start', 'green', String(year), [
      kicker('KwickWrapped'),
      heading('Your ' + year + ' On ' + opts.brand, true),
      para('Every show, every movie, every late night. Here is your year in review.'),
      partial ? para('Covers January 1 to ' + day(me.through) + '.') : null,
      el('div', 'kww-spacer'),
      el('span', 'kww-badge', 'Tap To Start')
    ]);

    if (!me.enough) {
      card('quiet', 'A Quiet Year', 'blue', 'QUIET', [
        kicker('A Quiet Year'),
        number(me.hours || 0, { decimals: 1 }),
        el('p', 'kww-unit', me.hours === 1 ? 'Hour Watched' : 'Hours Watched'),
        para('Not much on the screen this year, so there is not enough to build your full Wrapped. Watch a little more and next year\'s is yours.')
      ]);
    } else {
      // 2. time watched
      var days = me.hours / 24;
      card('hours', 'Time Watched', 'green', 'HOURS', [
        kicker('Time Watched'),
        number(me.hours),
        el('p', 'kww-unit', 'Hours Watched'),
        para(days >= 2 ? 'That is **' + (Math.round(days * 10) / 10) + ' days** of non-stop watching.' : 'Every minute of it on ' + opts.brand + '.'),
        tiles([
          { value: whole(me.plays), label: 'Plays' },
          { value: whole(me.days_active), label: 'Days Watched' },
          { value: whole((me.counts.shows || 0) + (me.counts.movies || 0)), label: 'Titles' }
        ])
      ]);

      // 3 + 4. shows
      var shows = me.top_shows || [];
      if (shows.length) {
        card('shows', 'Top Shows', 'blue', 'SHOWS', [
          kicker('Top Shows'),
          heading('Your Top ' + (shows.length > 1 ? shows.length + ' Shows' : 'Show')),
          list(shows.map(function (s) {
            return { title: s.title, img: s.img, sub: hrs(s.hours) + ' Hours · ' + plural(s.episodes, 'Episode', 'Episodes') };
          }))
        ]);
        var s1 = shows[0], fan = null;
        // The data file says where this member stands among the show's fans (1, 2, 3 or "top10"),
        // and only when there was a crowd to be ahead of. It never says how many fans there are.
        if (s1.fan === 1 || s1.fan === 2 || s1.fan === 3) fan = 'You Are Its #' + s1.fan + ' Fan';
        else if (s1.fan === 'top10') fan = 'Top 10% Of Its Fans';
        card('show1', 'Your #1 Show', 'purple', '#1', [
          kicker('Your #1 Show'),
          art(s1.img, s1.title, 'kww-hero-art', 400, 600),
          heading(s1.title),
          para('**' + hrs(s1.hours) + ' hours** across ' + plural(s1.episodes, 'episode', 'episodes') + '.'),
          fan ? el('span', 'kww-badge', fan) : null
        ], true);
      }

      // 5. movies
      var movies = me.top_movies || [];
      if (movies.length) {
        card('movies', 'Top Movies', 'orange', 'MOVIES', [
          kicker('Top Movies'),
          heading('Your Top ' + (movies.length > 1 ? movies.length + ' Movies' : 'Movie')),
          list(movies.map(function (m) {
            return { title: m.title + (m.year ? ' (' + m.year + ')' : ''), img: m.img,
                     sub: m.times > 1 ? 'Watched ' + m.times + ' Times · ' + hrs(m.hours) + ' Hours' : hrs(m.hours) + ' Hours' };
          }))
        ]);
      }

      // 6. biggest binge
      if (me.binge) {
        var b = me.binge;
        card('binge', 'Biggest Binge', 'pink', 'BINGE', [
          kicker('Biggest Binge'),
          number(b.hours, { decimals: 1 }),
          el('p', 'kww-unit', 'Hours In One Day'),
          heading(day(b.date, true)),
          para(b.episodes > 1 ? 'Mostly **' + b.title + '**, ' + b.episodes + ' episodes of it.' : 'Mostly **' + b.title + '**.')
        ]);
      }

      // 7. the year by month
      if (me.months) {
        var top = (me.top_month || 1) - 1;
        card('months', 'Your Year', 'teal', MONTHS[top].slice(0, 3).toUpperCase(), [
          kicker('Your Year'),
          heading(MONTHS[top] + ' Was Your Biggest Month'),
          bars(me.months, MONTHS.map(function (m) { return m.charAt(0); }), top),
          para('**' + hrs(me.months[top]) + ' hours** watched that month.')
        ]);
      }

      // 8. the clock (the data is in world time; shift it to this viewer's own clock)
      if (me.hours_utc) {
        var shift = Math.round(-new Date().getTimezoneOffset() / 60);
        var local = [];
        for (var h = 0; h < 24; h++) local.push(me.hours_utc[((h - shift) % 24 + 24) % 24] || 0);
        var peak = local.indexOf(Math.max.apply(null, local));
        var sum = function (from) { var t = 0; for (var i = 0; i < 6; i++) t += local[(from + i) % 24]; return t; };
        var kinds = [['Night Owl', sum(22)], ['Early Bird', sum(4)], ['Daytime Watcher', sum(10)], ['Prime Time Regular', sum(16)]];
        kinds.sort(function (a, c) { return c[1] - a[1]; });
        var wd = me.weekdays || [];
        var bestDay = wd.indexOf(Math.max.apply(null, wd.concat([0])));
        var labels = local.map(function (_, i) { return i === 0 ? '12AM' : i === 6 ? '6AM' : i === 12 ? '12PM' : i === 18 ? '6PM' : ''; });
        card('clock', 'When You Watch', 'gold', 'CLOCK', [
          kicker('When You Watch'),
          heading('You Are A ' + kinds[0][0]),
          bars(local, labels, peak, 'is-day'),
          para('Your peak hour is **' + clock(peak) + '**' + (bestDay >= 0 ? ', and **' + DAYS[bestDay] + '** is your biggest day.' : '.'))
        ]);
      }

      // 9. devices
      var dev = me.devices || [];
      if (dev.length) {
        var meters = el('div', 'kww-meters');
        dev.forEach(function (d) {
          var m = el('div', 'kww-meter');
          var t = el('div', 'kww-meter-top');
          t.appendChild(el('span', '', d.name));
          t.appendChild(el('span', '', d.pct + '%'));
          var track = el('div', 'kww-meter-track');
          var fill = el('i');
          fill.style.setProperty('--w', String(Math.max(2, d.pct)));
          track.appendChild(fill);
          m.appendChild(t);
          m.appendChild(track);
          meters.appendChild(m);
        });
        card('devices', 'Where You Watch', 'blue', 'SCREEN', [
          kicker('Where You Watch'),
          heading('Mostly On ' + dev[0].name),
          meters
        ]);
      }

      // 10. streak
      if (me.streak && me.streak.days >= 3) {
        card('streak', 'Longest Streak', 'red', 'STREAK', [
          kicker('Longest Streak'),
          number(me.streak.days),
          el('p', 'kww-unit', 'Days In A Row'),
          para('From **' + day(me.streak.from) + '** to **' + day(me.streak.to) + '** you did not miss a day.')
        ]);
      }

      // 11. how you rank
      // Never how many members there are (a rule of this project). So it is ONE of two
      // things, never both, because a place and a percentage together give the total away:
      // the ten biggest watchers see their place, the rest of the top half see a percentage,
      // and the lower half get no card (a place like #250 would say there are at least 250).
      if (stand.rank) {
        card('rank', 'Among Members', 'purple', 'RANK', [
          kicker('Among Members'),
          number(stand.rank, { before: '#', mid: true }),
          el('p', 'kww-unit', 'By Hours Watched'),
          para(stand.rank === 1 ? '**Nobody** watched more than you in ' + year + '.'
                                : 'One of the **ten biggest watchers** of ' + year + '.')
        ]);
      } else if (stand.pct) {
        card('rank', 'Among Members', 'purple', 'RANK', [
          kicker('Among Members'),
          number(stand.pct, { before: 'Top ', after: '%', mid: true }),
          el('p', 'kww-unit', 'Of All Members'),
          para('You watched more than **' + (100 - stand.pct) + '%** of members this year.')
        ]);
      }
    }

    // 12. everybody together (names no one)
    if (com.hours) {
      var rows = [];
      if (com.top_shows && com.top_shows[0]) rows.push({ title: com.top_shows[0].title, img: com.top_shows[0].img, sub: 'Most-Watched Show' });
      if (com.top_movies && com.top_movies[0]) rows.push({ title: com.top_movies[0].title, img: com.top_movies[0].img, sub: 'Most-Watched Movie' });
      card('all', 'All Of Us', 'teal', 'US', [
        kicker('All Of Us'),
        number(com.hours, { mid: true }),
        el('p', 'kww-unit', 'Hours Watched Together'),
        para('Everyone\'s **' + year + '**, added up.'),
        rows.length ? list(rows) : null
      ]);
    }

    // 13. the wrap-up
    if (me.enough) {
      var sum2 = [{ value: hrs(me.hours), label: 'Hours' }];
      var stood = !!(stand.rank || stand.pct);
      if (stand.rank) sum2.push({ value: '#' + stand.rank, label: 'Among Members' });
      else if (stand.pct) sum2.push({ value: 'Top ' + stand.pct + '%', label: 'Of Members' });
      else if (me.streak) sum2.push({ value: String(me.streak.days), label: 'Day Streak' });
      if (me.top_shows && me.top_shows[0]) sum2.push({ value: me.top_shows[0].title, label: 'Top Show', text: true });
      if (me.top_movies && me.top_movies[0]) sum2.push({ value: me.top_movies[0].title, label: 'Top Movie', text: true });
      if (me.binge) sum2.push({ value: hrs(me.binge.hours) + 'h', label: 'Biggest Binge' });
      if (me.streak && stood && sum2.length < 6) sum2.push({ value: String(me.streak.days), label: 'Day Streak' });
      card('end', 'That\'s A Wrap', 'green', String(year), [
        kicker('Your ' + year),
        heading('That\'s A Wrap', true),
        tiles(sum2.slice(0, 6), true),
        para('Share it or save it as a picture with the buttons below. See you in ' + (year + 1) + '.')
      ]);
    } else {
      card('end', 'See You Next Year', 'green', String(year), [
        kicker('Your ' + year),
        heading('See You In ' + (year + 1), true),
        para('Thanks for being part of ' + opts.brand + '.')
      ]);
    }

    // The last card, for everyone: tell a friend. The Save Picture
    // button stays on screen here too, since the picture is the thing a member would send.
    card('share', 'Share With A Friend', 'pink', 'SHARE', [
      kicker('One Last Thing'),
      heading('Share ' + opts.brand + ' With A Friend', true),
      para('Know someone who would love it? Send them our way. Members telling their friends is **what keeps our servers alive** ❤️'),
      opts.site ? el('div', 'kww-badge', opts.site) : null
    ]);
    return cards;
  }

  // ------------------------------------------------------------ the picture to save or share
  function fit(ctx, text, max, size, family, weight) {
    var s = size;
    do { ctx.font = weight + ' ' + s + 'px ' + family; s -= 2; } while (ctx.measureText(text).width > max && s > 22);
    if (ctx.measureText(text).width > max) {
      while (text.length > 4 && ctx.measureText(text + '…').width > max) text = text.slice(0, -1);
      text += '…';
    }
    return text;
  }
  function picture(root, data, opts) {
    var me = data.me, css = getComputedStyle(root);
    var tok = function (n, d) { return (css.getPropertyValue(n) || '').trim() || d; };
    var surface = tok('--kww-surface', '#fefdfb'), ink = tok('--kww-text', '#13110e'), muted = tok('--kww-muted', '#7a7268');
    var frame = tok('--kww-frame', '#13110e'), acc = ACC.green;
    var display = '"Barlow Condensed","Arial Narrow",Impact,sans-serif', body = '"Outfit","Segoe UI",Arial,sans-serif', mono = 'Consolas,"Courier New",monospace';
    var W = 1080, H = 1920, c = document.createElement('canvas');
    c.width = W; c.height = H;
    var x = c.getContext('2d');
    x.fillStyle = surface; x.fillRect(0, 0, W, H);
    var glow = function (cx, cy, r, a) {
      var g = x.createRadialGradient(cx, cy, 0, cx, cy, r);
      g.addColorStop(0, acc + a); g.addColorStop(1, acc + '00');
      x.fillStyle = g; x.fillRect(0, 0, W, H);
    };
    glow(0, 0, 900, '55'); glow(W, H, 900, '40');
    // the hard-shadow frame
    x.fillStyle = acc; x.fillRect(72, 72, W - 120, H - 120);
    x.fillStyle = surface; x.fillRect(48, 48, W - 120, H - 120);
    glow(48, 48, 700, '33');
    x.lineWidth = 8; x.strokeStyle = frame; x.strokeRect(48, 48, W - 120, H - 120);
    var L = 120, R = W - 144;
    // the big faint year
    x.save(); x.translate(R + 20, H - 150); x.rotate(-8 * Math.PI / 180);
    x.font = '900 300px ' + display; x.textAlign = 'right'; x.lineWidth = 4; x.strokeStyle = acc + '3d'; x.strokeText(String(data.year), 0, 0); x.restore();
    x.textAlign = 'left'; x.textBaseline = 'alphabetic';
    x.fillStyle = muted; x.font = '700 34px ' + mono; x.fillText('K W I C K W R A P P E D', L, 190);
    x.fillStyle = ink;
    x.fillText(fit(x, 'My ' + data.year + ' On ' + opts.brand, R - L, 128, display, '900'), L, 320);
    x.fillStyle = acc; x.font = '900 330px ' + display; x.fillText(hrs(me.hours), L, 640);
    x.fillStyle = ink; x.font = '900 92px ' + display; x.fillText('Hours Watched', L, 740);
    var rows = [];
    if (me.top_shows && me.top_shows[0]) rows.push(['Top Show', me.top_shows[0].title]);
    if (me.top_movies && me.top_movies[0]) rows.push(['Top Movie', me.top_movies[0].title]);
    if (me.binge) rows.push(['Biggest Binge', hrs(me.binge.hours) + ' Hours On ' + day(me.binge.date)]);
    if (me.streak) rows.push(['Longest Streak', me.streak.days + ' Days In A Row']);
    var st = standing(me);
    if (st.rank) rows.push(['Among Members', '#' + st.rank + ' By Hours Watched']);
    else if (st.pct) rows.push(['Among Members', 'Top ' + st.pct + '%']);
    var y = 870;
    rows.slice(0, 5).forEach(function (r) {
      x.fillStyle = acc; x.fillRect(L, y - 62, 10, 150);
      x.fillStyle = muted; x.font = '700 32px ' + mono; x.fillText(r[0].toUpperCase(), L + 40, y - 20);
      x.fillStyle = ink;
      x.fillText(fit(x, r[1], R - L - 40, 76, display, '900'), L + 40, y + 62);
      y += 190;
    });
    x.fillStyle = muted; x.font = '600 36px ' + body; x.fillText(opts.site, L, H - 130);
    return c;
  }
  function savePicture(root, data, opts, button, tell) {
    var done = function (label) { var old = button.textContent; button.textContent = label; setTimeout(function () { button.textContent = old; }, 2200); };
    var go = function () {
      var canvas = picture(root, data, opts);
      canvas.toBlob(function (blob) {
        if (!blob) { done('Could Not Make The Picture'); return; }
        var name = 'KwickWrapped-' + data.year + '.png';
        var file = null;
        try { file = new File([blob], name, { type: 'image/png' }); } catch (e) { file = null; }
        if (file && navigator.canShare && navigator.canShare({ files: [file] })) {
          // A phone: its own share sheet opens with the picture. 'shared' is only said when the
          // member really sent or saved it there, not when they closed the sheet.
          tell('save', { how: 'share' });
          navigator.share({ files: [file], title: 'My ' + data.year + ' On ' + opts.brand }).then(function () { tell('shared', { to: 'app' }); }, function () {});
          return;
        }
        var a = document.createElement('a');
        a.href = URL.createObjectURL(blob); a.download = name;
        document.body.appendChild(a); a.click();
        setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 1500);
        tell('save', { how: 'file' });
        done('Picture Saved');
      }, 'image/png');
    };
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(go, go); else go();
  }

  // ------------------------------------------------------------ Share Your Wrapped
  // The Share button opens this panel. What it offers:
  //   the picture   Share To An App (a phone's own share sheet) and Copy Picture
  //   our community buttons that open the Discord, the Telegram and the forum (the links come
  //                 from the settings of whichever page shows the cards)
  //   anywhere else Facebook, X, WhatsApp, Reddit and Copy Link
  // The link is the member's own share page (opts.shareLink) when the page gave one, else the
  // site's address, else none at all (the buttons that need a link are then left out).
  // Nothing is sent anywhere until the member presses a button.
  function httpsLink(u) { return (typeof u === 'string' && /^https:\/\/[^\s"'<>\\]{4,300}$/.test(u)) ? u : ''; }
  function shareWords(data, opts) {
    var me = data.me, words = 'My ' + data.year + ' on ' + opts.brand + ': ' + hrs(me.hours) + ' hours watched.';
    if (me.top_shows && me.top_shows[0]) words += ' Top show: ' + me.top_shows[0].title + '.';
    return words + ' #KwickWrapped';
  }
  function sharePanel(root, data, opts, opener, tell) {
    var own = httpsLink(opts.shareLink);
    var site = String(opts.site || '').replace(/^https?:\/\//i, '').replace(/\/+$/, '');
    var link = own || (site ? httpsLink('https://' + site) : '');
    var words = shareWords(data, opts), enc = encodeURIComponent;
    var both = link ? words + ' ' + link : words;
    var blob = null, picUrl = '', copiedPicAt = 0;

    var sheet = el('div', 'kww-sheet'), box = el('div', 'kww-sheet-box');
    box.setAttribute('role', 'dialog'); box.setAttribute('aria-modal', 'true'); box.setAttribute('aria-label', 'Share Your Wrapped');
    var top = el('div', 'kww-sheet-top');
    var shut = el('button', 'kww-btn kww-sheet-x', 'Close'); shut.type = 'button';
    top.appendChild(el('h2', 'kww-sheet-title', 'Share Your Wrapped')); top.appendChild(shut);
    var pic = el('img', 'kww-sheet-pic'); pic.alt = 'Your ' + data.year + ' picture'; pic.hidden = true;
    var say = el('p', 'kww-sheet-say', 'Making your picture…'); say.setAttribute('role', 'status');
    box.appendChild(top); box.appendChild(pic); box.appendChild(say);
    var note = function (text) { say.textContent = text; };

    var row = function (label) {
      box.appendChild(el('div', 'kww-sheet-label', label));
      var r = el('div', 'kww-sheet-row'); box.appendChild(r); return r;
    };
    var button = function (r, label, act) {
      var b = el('button', 'kww-btn', label); b.type = 'button'; b.addEventListener('click', act); r.appendChild(b); return b;
    };
    var away = function (r, label, href, to, before) {
      var a = el('a', 'kww-btn', label);
      a.href = href; a.target = '_blank'; a.rel = 'noopener noreferrer';
      a.addEventListener('click', function () { if (before) before(); else note('Opening ' + label + '.'); tell('shared', { to: to }); });
      r.appendChild(a); return a;
    };
    // An odd button out fills its row, so no row ends on a half-width gap.
    var tidy = function (r) {
      var seen = [];
      [].forEach.call(r.children, function (b) { b.classList.remove('is-last'); if (!b.hidden && !b.classList.contains('is-wide')) seen.push(b); });
      if (seen.length % 2) seen[seen.length - 1].classList.add('is-last');
    };
    var copyText = function (text, ok, bad) {
      var fail = function () { note(bad); };
      try {
        if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(function () { note(ok); }, fail);
        else fail();
      } catch (e) { fail(); }
    };

    // ---- the picture itself
    var picRow = row('The Picture');
    var file = function () { try { return new File([blob], 'KwickWrapped-' + data.year + '.png', { type: 'image/png' }); } catch (e) { return null; } };
    var appBtn = button(picRow, 'Share To An App', function () {
      var f = blob && file();
      if (!f) { note('The picture is not ready yet.'); return; }
      navigator.share({ files: [f], title: 'My ' + data.year + ' On ' + opts.brand, text: own ? words + ' ' + own : words })
        .then(function () { tell('shared', { to: 'app' }); note('Sent.'); }, function () {});
    });
    var copyPicBtn = button(picRow, 'Copy Picture', function () {
      if (!blob) { note('The picture is not ready yet.'); return; }
      try {
        navigator.clipboard.write([new window.ClipboardItem({ 'image/png': blob })]).then(function () {
          copiedPicAt = Date.now(); tell('save', { how: 'copy' });
          note('Picture copied. Paste it into Discord, Telegram or any chat.');
        }, function () { note('This browser would not copy the picture. Use Save Picture under the card instead.'); });
      } catch (e) { note('This browser would not copy the picture. Use Save Picture under the card instead.'); }
    });
    appBtn.hidden = true;
    copyPicBtn.hidden = !(navigator.clipboard && navigator.clipboard.write && window.ClipboardItem);
    tidy(picRow);

    // ---- our own community: the button opens it, with the link (or the picture just copied)
    // ready to paste
    var places = [['Discord', 'discord', httpsLink(opts.discord), 'Discord'], ['Telegram', 'telegram', httpsLink(opts.telegram), 'Telegram'],
      ['Forum', 'forum', httpsLink(opts.forum), 'the forum']].filter(function (p) { return p[2]; });
    if (places.length) {
      var ours = row('Our Community');
      places.forEach(function (p) {
        away(ours, p[0], p[2], p[1], function () {
          if (Date.now() - copiedPicAt < 120000) { note('Your picture is copied. Paste it in ' + p[3] + '.'); return; }
          copyText(both, (own ? 'Your link is copied.' : 'Copied.') + ' Paste it in ' + p[3] + '.',
            own ? 'Copy your link below, then paste it in ' + p[3] + '.' : 'Opening ' + p[3] + '. Save or copy your picture first, then post it there.');
        });
      });
      tidy(ours);
    }

    // ---- everywhere else: each of these takes a line of words and, when there is one, the link.
    // Facebook and Reddit share a link and nothing else, so with no link they are left out.
    var rest = row('Anywhere Else');
    if (link) away(rest, 'Facebook', 'https://www.facebook.com/sharer/sharer.php?u=' + enc(link), 'facebook');
    away(rest, 'X', 'https://twitter.com/intent/tweet?text=' + enc(words) + (link ? '&url=' + enc(link) : ''), 'x');
    away(rest, 'WhatsApp', 'https://wa.me/?text=' + enc(both), 'whatsapp');
    if (link) away(rest, 'Reddit', 'https://www.reddit.com/submit?url=' + enc(link) + '&title=' + enc(words), 'reddit');
    if (own) {
      var copyLink = button(rest, 'Copy Link', function () {
        tell('shared', { to: 'link' });
        copyText(own, 'Link copied. Anyone you send it to sees this picture, and nothing else of yours.', 'Select the link below and copy it.');
      });
      copyLink.classList.add('is-wide');
      var shown = el('input', 'kww-sheet-link'); shown.type = 'text'; shown.readOnly = true; shown.value = own;
      shown.setAttribute('aria-label', 'Your share link');
      shown.addEventListener('focus', function () { shown.select(); });
      box.appendChild(shown);
    }
    tidy(rest);

    var close = function () {
      document.removeEventListener('keydown', onKey, true);
      if (sheet.parentNode) sheet.parentNode.removeChild(sheet);
      if (picUrl) URL.revokeObjectURL(picUrl);
      try { opener.focus(); } catch (e) { /* the button is gone */ }
    };
    var onKey = function (e) { if (e.key === 'Escape') { e.stopPropagation(); close(); } };
    shut.addEventListener('click', close);
    sheet.addEventListener('click', function (e) { if (e.target === sheet) close(); });
    document.addEventListener('keydown', onKey, true);
    sheet.appendChild(box); root.appendChild(sheet);
    shut.focus();

    var draw = function () {
      picture(root, data, opts).toBlob(function (b) {
        if (!sheet.parentNode) return;
        if (!b) { note('The picture could not be made. The links below still work.'); return; }
        blob = b; picUrl = URL.createObjectURL(b);
        pic.src = picUrl; pic.hidden = false;
        var f = file();
        appBtn.hidden = !(f && navigator.canShare && navigator.canShare({ files: [f] }));
        tidy(picRow);
        note(own ? 'Send the picture, or share your own link.' : 'Send the picture to a friend or post it in the community.');
      }, 'image/png');
    };
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(draw, draw); else draw();
    return close;
  }
  // The picture on its own, for the public page a share link opens (nothing to tap through).
  function poster(target, data, options) {
    var opts = { brand: 'Jellyfin', site: '', dark: false };
    Object.keys(options || {}).forEach(function (k) { opts[k] = options[k]; });
    var root = el('div', 'kww kww-poster' + (opts.dark ? ' kww-dark' : ''));
    target.textContent = '';
    target.appendChild(root);
    if (!data || !data.me) return;
    var draw = function () {
      var img = el('img', 'kww-poster-pic');
      img.alt = 'A ' + opts.brand + ' member\'s ' + data.year + ' in review: ' + hrs(data.me.hours) + ' hours watched';
      img.src = picture(root, data, opts).toDataURL('image/png');
      root.appendChild(img);
    };
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(draw, draw); else draw();
  }

  // ------------------------------------------------------------ putting it on the page
  function mount(target, data, options) {
    var opts = { brand: 'Jellyfin', site: '', imageBase: '', dark: false, header: true };
    Object.keys(options || {}).forEach(function (k) { opts[k] = options[k]; });
    if (!opts.image) {
      opts.image = function (path, w, h) {
        return opts.imageBase + path + (path.indexOf('?') < 0 ? '?' : '&') + 'fillWidth=' + w + '&fillHeight=' + h + '&quality=85';
      };
    }
    if (opts.still) calm = true;                       // no movement at all (used for test screenshots)
    var root = el('div', 'kww' + (opts.dark ? ' kww-dark' : '') + (opts.still ? ' kww-still' : ''));
    target.textContent = '';
    target.appendChild(root);
    if (!data || !data.me) {
      root.appendChild(el('div', 'kww-note', 'Your KwickWrapped is not ready yet. Check back soon.'));
      return null;
    }
    if (opts.header) {
      var head = el('div', 'kww-head');
      head.appendChild(el('h1', 'kww-title', 'KwickWrapped ' + data.year));
      head.appendChild(el('div', 'kww-sub', 'Your year on ' + opts.brand + ', in review.'));
      root.appendChild(head);
    }
    var cards = build(data, opts), at = 0, slide = null;
    // Counting, for the plugin's own numbers (who opened their Wrapped, how far they got, who
    // saved the picture). The cards send nothing anywhere
    // themselves: the page around them hands in opts.track, and without it nothing is counted.
    // What is told: 'open' (once), 'card' (each time a new furthest card is reached, with its
    // number and name), 'replay', 'save' and 'shared' (with where to: app, discord, telegram,
    // forum, facebook, x, whatsapp, reddit or link). Never anything the member watched.
    var furthest = 0;
    var tell = function (name, info) {
      if (typeof opts.track !== 'function') return;
      try { opts.track(name, info || {}); } catch (e) { /* counting must never break the cards */ }
    };
    var stage = el('div', 'kww-stage');
    var frame = el('div', 'kww-frame');
    frame.tabIndex = 0;
    frame.setAttribute('role', 'region');
    frame.setAttribute('aria-roledescription', 'carousel');
    frame.setAttribute('aria-label', 'KwickWrapped ' + data.year);
    var barRow = el('div', 'kww-bars');
    cards.forEach(function () { barRow.appendChild(el('i')); });
    var brand = el('div', 'kww-brand');
    var brandL = el('span', '', 'KWICKWRAPPED ' + data.year), brandR = el('span', '');
    brand.appendChild(brandL); brand.appendChild(brandR);
    var prevTap = el('button', 'kww-tap kww-tap-prev'), nextTap = el('button', 'kww-tap kww-tap-next');
    prevTap.type = nextTap.type = 'button';
    prevTap.tabIndex = nextTap.tabIndex = -1;
    prevTap.setAttribute('aria-hidden', 'true'); nextTap.setAttribute('aria-hidden', 'true');
    frame.appendChild(barRow); frame.appendChild(prevTap); frame.appendChild(nextTap); frame.appendChild(brand);

    var controls = el('div', 'kww-controls');
    var back = el('button', 'kww-btn', 'Back'), next = el('button', 'kww-btn is-main', 'Next'), save = el('button', 'kww-btn is-main', 'Save Picture');
    var share = el('button', 'kww-btn is-main', 'Share');
    back.type = next.type = save.type = share.type = 'button';
    controls.appendChild(back); controls.appendChild(next);
    var hint = el('p', 'kww-hint', 'Tap the card, or use the arrow keys.');
    // One spot under Back / Next. It holds Share and Save Picture on the cards that have them and
    // the hint on the others (Save Picture goes on its own row, below Back / Next). Both sit
    // in the same spot, so the page is the same height on every card and nothing jumps.
    var under = el('div', 'kww-under'), pair = el('div', 'kww-pair');
    pair.appendChild(share); pair.appendChild(save);
    under.appendChild(pair); under.appendChild(hint);
    stage.appendChild(frame); stage.appendChild(controls); stage.appendChild(under);
    root.appendChild(stage);

    function show(i) {
      at = Math.max(0, Math.min(cards.length - 1, i));
      var c = cards[at];
      if (slide) frame.removeChild(slide);
      slide = el('div', 'kww-slide' + (c.center ? ' kww-center' : ''));
      slide.setAttribute('role', 'group');
      slide.setAttribute('aria-roledescription', 'slide');
      slide.setAttribute('aria-label', (at + 1) + ' of ' + cards.length + ': ' + c.label);
      frame.style.setProperty('--kww-acc', c.accent);
      var n = 0;
      if (c.word) slide.appendChild(el('div', 'kww-word', c.word));
      c.nodes.forEach(function (node) {
        if (!node) return;
        node.style.setProperty('--n', String(n++));
        slide.appendChild(node);
      });
      frame.insertBefore(slide, prevTap);
      Array.prototype.forEach.call(barRow.children, function (b, k) { b.className = k < at ? 'is-done' : k === at ? 'is-now' : ''; });
      brandR.textContent = (at + 1) + ' / ' + cards.length;
      back.disabled = at === 0;
      var last = at === cards.length - 1;
      next.textContent = last ? 'Watch Again' : 'Next';
      // Share and Save Picture show on the wrap-up card and on the share card after it.
      var canSave = !!(data.me.enough && (c.id === 'end' || c.id === 'share'));
      pair.classList.toggle('is-off', !canSave);
      hint.classList.toggle('is-off', canSave);
      if (at > furthest) { furthest = at; tell('card', { i: at + 1, of: cards.length, id: c.id }); }
      runCounts(slide);
    }
    function go(step) {
      if (step > 0 && at === cards.length - 1) return;
      show(at + step);
    }
    var swiped = 0, downX = null;
    frame.addEventListener('pointerdown', function (e) { downX = e.clientX; });
    frame.addEventListener('pointerup', function (e) {
      if (downX === null) return;
      var dx = e.clientX - downX; downX = null;
      if (Math.abs(dx) > 45) { swiped = Date.now(); go(dx < 0 ? 1 : -1); }
    });
    prevTap.addEventListener('click', function () { if (Date.now() - swiped > 350) go(-1); });
    nextTap.addEventListener('click', function () { if (Date.now() - swiped > 350) go(1); });
    back.addEventListener('click', function () { go(-1); });
    next.addEventListener('click', function () { if (at === cards.length - 1) { tell('replay'); show(0); } else go(1); });
    save.addEventListener('click', function () { savePicture(root, data, opts, save, tell); });
    share.addEventListener('click', function () { sharePanel(root, data, opts, share, tell); });
    frame.addEventListener('keydown', function (e) {
      if (e.key === 'ArrowRight' || e.key === ' ' || e.key === 'Enter') { e.preventDefault(); go(1); }
      else if (e.key === 'ArrowLeft') { e.preventDefault(); go(-1); }
    });
    show(0);
    tell('open', { of: cards.length });
    return { show: show, count: cards.length, picture: function () { return picture(root, data, opts); } };
  }

  window.KwickWrapped = { mount: mount, poster: poster, version: VERSION };
})();

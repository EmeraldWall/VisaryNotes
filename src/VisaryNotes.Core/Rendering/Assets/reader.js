// The script of every page the app shows. The app calls the vn* functions; the page answers with messages.
// window.vnConfig is set before this script: highlights, taskBoxes, paged ("original", "flow" or absent), colours.
(function () {
  'use strict';
  var config = window.vnConfig || {};

  // Messages go out as one visary://msg navigation holding a JSON list. A second navigation started before the first
  // is handled replaces it, and a busy phone can take long over one. So each waits until the app says it has the one
  // before (vnGot), and is sent again when that does not come. The app knows a repeat by its number.
  var queue = [], batch = null, turn = Math.floor(Math.random() * 1e9), again;
  function send(kind, args) {
    var m = args || {};
    m.k = kind;
    queue.push(m);
    setTimeout(flush, 0);
  }
  function flush() {
    if (batch || !queue.length) return;
    batch = JSON.stringify(queue);
    queue = [];
    turn++;
    go(20);
  }
  function go(tries) {
    if (window.vnSink) { window.vnSink(batch); window.vnGot(turn); return; }
    window.location.href = 'visary://msg?n=' + turn + '&d=' + encodeURIComponent(batch);
    again = setTimeout(function () { if (tries) go(tries - 1); else window.vnGot(turn); }, 500);
  }
  window.vnGot = function (n) {
    if (n !== turn || !batch) return;
    clearTimeout(again);
    batch = null;
    setTimeout(flush, 0);
  };

  // Where something is on the screen. The pages of a desk are made smaller with zoom, and WebViews before 128 give the
  // places of what is inside in its own pixels, as if it were not (fit finds out which kind this is).
  var deskZoom = 1, deskScale = 1;
  function onScreen(box, node) {
    var el = node && (node.nodeType === 1 ? node : node.parentNode), k = deskScale;
    if (k === 1 || !el || !el.closest('.desk')) return box;
    return { left: box.left * k, top: box.top * k, right: box.right * k, bottom: box.bottom * k, width: box.width * k, height: box.height * k };
  }
  function boxOf(el) { return onScreen(el.getBoundingClientRect(), el); }
  function rangeBox(r) { return onScreen(r.getBoundingClientRect(), r.startContainer); }
  function rangeBoxes(r) { return Array.prototype.map.call(r.getClientRects(), function (b) { return onScreen(b, r.startContainer); }); }

  function topInset() {
    return parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--vn-top')) || 0;
  }

  // Text positions. A passage is found by its words and the words around it, with every run of white space counted
  // as one space, so it is found again in the other view, at another text size and across bold or line breaks.
  var blockTags = /^(P|DIV|LI|H[1-6]|TD|TH|TR|DT|DD|SECTION|BLOCKQUOTE|PRE|FIGURE|BR|UL|OL|TABLE|MAIN)$/;
  function blockOf(node) {
    var e = node.parentNode;
    while (e && !blockTags.test(e.tagName)) e = e.parentNode;
    return e;
  }
  function indexOf(root) {
    var walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode: function (n) { return n.parentNode.closest('script,style,.no-index') ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT; }
    });
    var text = '', parts = [], node, lastBlock = null;
    while ((node = walker.nextNode())) {
      var flat = node.nodeValue.replace(/[\s\u200b]+/g, ' ');
      if (flat === '') continue;
      var block = blockOf(node);
      if (lastBlock && block !== lastBlock && text.slice(-1) !== ' ') text += ' ';
      lastBlock = block;
      var skip = flat[0] === ' ' && (text === '' || text.slice(-1) === ' ') ? 1 : 0;
      if (flat.length <= skip) continue;
      parts.push({ node: node, start: text.length, skip: skip });
      text += flat.slice(skip);
    }
    return { text: text, parts: parts };
  }
  // The place in a text node for a place in the flattened text, and back.
  function toNode(index, at, end) {
    var lo = 0, hi = index.parts.length - 1, target = end ? at - 1 : at;
    while (lo < hi) { var mid = (lo + hi + 1) >> 1; if (index.parts[mid].start <= target) lo = mid; else hi = mid - 1; }
    var part = index.parts[lo]; if (!part) return null;
    var want = target - part.start + part.skip, raw = part.node.nodeValue, seen = 0, i = 0;
    while (i < raw.length) {
      var j = i;
      if (/[\s\u200b]/.test(raw[i])) while (j + 1 < raw.length && /[\s\u200b]/.test(raw[j + 1])) j++;
      if (seen === want) return { node: part.node, offset: end ? j + 1 : i };
      seen++; i = j + 1;
    }
    return { node: part.node, offset: raw.length };
  }
  function fromNode(index, node, offset) {
    if (node.nodeType !== 3) {
      var after = node.childNodes[offset] || null, k;
      for (k = 0; k < index.parts.length; k++) {
        var n = index.parts[k].node;
        if (after ? (after === n || after.contains(n) || (after.compareDocumentPosition(n) & 4)) : false) return index.parts[k].start;
        if (!after && !(node.contains(n)) && (node.compareDocumentPosition(n) & 4)) return index.parts[k].start;
      }
      return index.text.length;
    }
    for (var p = 0; p < index.parts.length; p++) {
      if (index.parts[p].node !== node) continue;
      return index.parts[p].start + Math.max(0, node.nodeValue.slice(0, offset).replace(/[\s\u200b]+/g, ' ').length - index.parts[p].skip);
    }
    return -1;
  }
  function flat(s) { return (s || '').replace(/[\s\u200b]+/g, ' ').trim(); }
  function common(a, b, fromEnd) {
    var n = 0, max = Math.min(a.length, b.length);
    while (n < max && (fromEnd ? a[a.length - 1 - n] === b[b.length - 1 - n] : a[n] === b[n])) n++;
    return n;
  }
  function locate(index, mark) {
    var text = flat(mark.t), best = -1, score = -1;
    if (!text) return null;
    var before = flat(mark.b), after = flat(mark.a);
    for (var i = index.text.indexOf(text); i >= 0; i = index.text.indexOf(text, i + 1)) {
      var s = common(index.text.slice(Math.max(0, i - 80), i).trim(), before, true) + common(index.text.slice(i + text.length, i + text.length + 80).trim(), after, false);
      if (s > score) { score = s; best = i; }
    }
    if (best < 0) return null;
    var from = toNode(index, best, false), to = toNode(index, best + text.length, true);
    if (!from || !to) return null;
    var range = document.createRange();
    range.setStart(from.node, from.offset);
    range.setEnd(to.node, to.offset);
    return range;
  }

  // Highlights are painted with the browser's own highlight layer. The page is never cut up to show them, so
  // passages may overlap and may run across paragraphs.
  var marks = (config.highlights || []).slice(), ranges = [];
  var canPaint = !!(window.CSS && CSS.highlights && window.Highlight);
  // A phone whose WebView is too old for the highlight layer gets boxes laid over the text instead.
  function paintBoxes(name, list) {
    var old = document.getElementById(name);
    if (old) old.remove();
    if (!list.length) return;
    var layer = document.createElement('div');
    layer.id = name;
    layer.className = 'mark-boxes no-index';
    var origin = document.body.getBoundingClientRect();
    list.forEach(function (r) {
      rangeBoxes(r).forEach(function (b) {
        var d = document.createElement('div');
        d.style.cssText = 'left:' + (b.left - origin.left) + 'px;top:' + (b.top - origin.top) + 'px;width:' + b.width + 'px;height:' + b.height + 'px';
        layer.appendChild(d);
      });
    });
    document.body.appendChild(layer);
  }
  function paint(name, list) {
    if (!canPaint) { paintBoxes(name, list); return; }
    if (!list.length) { CSS.highlights.delete(name); return; }
    var h = new Highlight();
    list.forEach(function (r) { h.add(r); });
    CSS.highlights.set(name, h);
  }
  function pageElement(n) { return document.querySelector('[data-page="' + n + '"]'); }
  function rootsFor(mark) {
    if (!config.paged) return [document.body];
    var el = mark.p ? pageElement(mark.p) : null;
    return el ? [el] : Array.prototype.slice.call(document.querySelectorAll('[data-page][data-ready]'));
  }
  var paintTimer;
  function paintMarks() {
    var cache = new Map();
    ranges = [];
    marks.forEach(function (m) {
      var roots = rootsFor(m);
      for (var i = 0; i < roots.length; i++) {
        if (!cache.has(roots[i])) cache.set(roots[i], indexOf(roots[i]));
        var r = locate(cache.get(roots[i]), m);
        if (r) { ranges.push({ id: m.i, range: r }); break; }
      }
    });
    paint('vn-hl', ranges.map(function (r) { return r.range; }));
  }
  function repaintSoon() { clearTimeout(paintTimer); paintTimer = setTimeout(function () { paintMarks(); paintFind(); reveal(); }, 60); }
  window.vnSetHighlights = function (list) { marks = list; paintMarks(); };

  function markAt(x, y) {
    var spot = document.caretRangeFromPoint ? document.caretRangeFromPoint(x, y) : null;
    if (!spot) return null;
    for (var i = ranges.length - 1; i >= 0; i--) {
      if (!ranges[i].range.isPointInRange(spot.startContainer, spot.startOffset)) continue;
      var boxes = rangeBoxes(ranges[i].range);
      for (var j = 0; j < boxes.length; j++)
        if (x >= boxes[j].left - 4 && x <= boxes[j].right + 4 && y >= boxes[j].top - 4 && y <= boxes[j].bottom + 4) return ranges[i].id;
    }
    return null;
  }

  // The selected passage with the words on either side and its page. The app asks when a toolbar action is chosen.
  window.vnTakeSelection = function () {
    var sel = window.getSelection();
    if (!sel || !sel.rangeCount || !sel.toString().trim()) return '';
    var range = sel.getRangeAt(0);
    var start = range.startContainer.nodeType === 1 ? range.startContainer : range.startContainer.parentNode;
    var page = start.closest('[data-page]');
    var root = page || document.body;
    var index = indexOf(root), from = fromNode(index, range.startContainer, range.startOffset);
    var text = flat(sel.toString());
    // Lines keep their breaks in the quote; the place is found by the flattened text.
    var out = { text: sel.toString().trim(), before: '', after: '', page: page ? +page.getAttribute('data-page') : 0 };
    if (from >= 0) {
      if (index.text[from] === ' ') from++;
      out.before = index.text.slice(Math.max(0, from - 64), from);
      out.after = index.text.slice(from + text.length, from + text.length + 64);
    }
    sel.removeAllRanges();
    return JSON.stringify(out);
  };

  // Going to a highlight: on a paged document its page is brought in first and the passage found once it is there.
  var wanted = null;
  function reveal() {
    if (wanted === null) return;
    var hit = ranges.filter(function (r) { return r.id === wanted; })[0];
    if (!hit) return;
    wanted = null;
    var box = rangeBox(hit.range);
    window.scrollTo(0, box.top + window.scrollY - topInset() - window.innerHeight * 0.2);
    paint('vn-find-now', [hit.range]);
    setTimeout(function () { paint('vn-find-now', []); }, 1600);
  }
  window.vnGoMark = function (id) {
    var mark = marks.filter(function (m) { return m.i === id; })[0];
    if (!mark) return;
    wanted = id;
    if (config.paged && mark.p) window.vnGoPage(mark.p);
    repaintSoon();
  };

  if (config.taskBoxes) {
    // In a note's view each task box can be ticked; the app finds the task by its position.
    Array.prototype.forEach.call(document.querySelectorAll('li.task-list-item input[type=checkbox]'), function (box, i) {
      box.disabled = false;
      box.addEventListener('click', function (e) { e.stopPropagation(); send('task', { i: i }); });
    });
  }
  // Changing the document: a tap on a paragraph or a cell names it, and the app asks for the new text.
  var editing = false;
  window.vnEditing = function (on) {
    editing = on;
    document.documentElement.classList.toggle('editing', on);
  };
  window.vnParagraph = function (p, html) {
    var old = document.querySelector('[data-p="' + p + '"]');
    if (!old) return;
    if (html === null) old.remove(); else old.outerHTML = html;
    repaintSoon();
  };
  function editAt(e) {
    var cell = isBook && e.target.closest('[data-c]');
    if (cell) send('cell', { s: +active.getAttribute('data-page'), r: +cell.closest('[data-row]').getAttribute('data-row'), c: +cell.getAttribute('data-c') });
    var p = !isBook && e.target.closest('[data-p]');
    if (!p && !isBook) {
      // On a slide another shape can lie over the text.
      document.elementsFromPoint(e.clientX, e.clientY).some(function (x) { return (p = x.closest('[data-p]')); });
    }
    if (!p && !isBook) {
      // A tap beside the text of a list item, a table cell or a box on a slide means the paragraph nearest to it.
      var box = e.target.closest('li,td,th,dt,dd,.sh'), least = Infinity;
      if (box) box.querySelectorAll('[data-p]').forEach(function (x) {
        var r = boxOf(x), far = Math.max(r.top - e.clientY, e.clientY - r.bottom, 0);
        if (far < least) { least = far; p = x; }
      });
    }
    if (p) send('edit', { p: +p.getAttribute('data-p') });
  }
  document.addEventListener('click', function (e) {
    if (!editing || e.target.closest('.tabs')) return;
    e.preventDefault();
    e.stopPropagation();
    editAt(e);
  }, true);

  // Signing and writing on a PDF. Every mark is kept as data in fractions of its page (PageStamps.cs says what is in
  // it), so it means the same place on the screen and in the file. The app keeps the history and saves.
  var stamps = [], marking = false, pen = null, chosen = -1;
  var INKS = ['1A3E8C', '111111', 'C0261C'];
  function shapeOf(page) { return parseFloat(page.getAttribute('data-w')) / parseFloat(page.getAttribute('data-h')); }
  function svgOf(s, page) {
    var ns = 'http://www.w3.org/2000/svg', svg = document.createElementNS(ns, 'svg'), wide = s.w / s.h * shapeOf(page) * 100;
    svg.setAttribute('viewBox', '0 0 ' + wide.toFixed(3) + ' 100');
    function at(v, i) { return (v * (i % 2 ? 100 : wide)).toFixed(3); }
    var path = document.createElementNS(ns, 'path');
    if (s.t === 'ink') {
      path.setAttribute('d', s.l.map(function (l) {
        function x(i) { return l[Math.max(0, Math.min(l.length / 2 - 1, i)) * 2]; }
        function y(i) { return l[Math.max(0, Math.min(l.length / 2 - 1, i)) * 2 + 1]; }
        var d = 'M' + at(l[0], 0) + ' ' + at(l[1], 1), n = l.length / 2;
        if (n === 1) d += 'l0.01 0';
        for (var i = 0; i < n - 1; i++)
          d += 'C' + [x(i) + (x(i + 1) - x(i - 1)) / 6, y(i) + (y(i + 1) - y(i - 1)) / 6, x(i + 1) - (x(i + 2) - x(i)) / 6, y(i + 1) - (y(i + 2) - y(i)) / 6, x(i + 1), y(i + 1)].map(at).join(' ');
        return d;
      }).join(''));
      path.setAttribute('fill', 'none');
      path.setAttribute('stroke', '#' + s.c);
      path.setAttribute('stroke-width', s.k * shapeOf(page) / s.h * 100);
      path.setAttribute('stroke-linecap', 'round');
      path.setAttribute('stroke-linejoin', 'round');
    } else {
      path.setAttribute('d', s.d.map(function (m) { return m[0] + m.slice(1).map(at).join(' '); }).join(''));
      path.setAttribute('fill', '#' + s.c);
    }
    svg.appendChild(path);
    return svg;
  }
  function drawStamps(n) {
    var page = pageElement(n);
    if (!page) return;
    var layer = page.querySelector('.stamps');
    if (!layer) { layer = document.createElement('div'); layer.className = 'stamps no-index'; page.appendChild(layer); }
    layer.textContent = '';
    stamps.forEach(function (s, i) {
      if (s.p !== n) return;
      var box = document.createElement('div');
      box.className = 'stamp' + (i === chosen ? ' chosen' : '');
      box.setAttribute('data-i', i);
      box.style.left = s.x * 100 + '%'; box.style.top = s.y * 100 + '%';
      if (s.t === 'text') {
        box.className += ' words';
        box.textContent = s.v;
        box.style.color = '#' + s.c;
        box.style.fontSize = s.s * parseFloat(page.getAttribute('data-w')) * 96 / 25.4 + 'px';
      } else {
        box.style.width = s.w * 100 + '%'; box.style.height = s.h * 100 + '%';
        box.appendChild(svgOf(s, page));
      }
      if (i === chosen) ['size', 'ink', 'off'].forEach(function (what) {
        var b = document.createElement('button');
        b.className = what;
        b.setAttribute('aria-label', (config.words || {})[what] || what);
        if (what === 'ink') b.style.setProperty('--dot', '#' + INKS[(INKS.indexOf(s.c) + 1) % INKS.length]);
        box.appendChild(b);
      });
      layer.appendChild(box);
    });
  }
  function choose(i) {
    var before = chosen;
    chosen = i;
    if (before >= 0 && stamps[before]) drawStamps(stamps[before].p);
    if (i >= 0) drawStamps(stamps[i].p);
  }
  window.vnMarking = function (on) {
    marking = on; chosen = -1; pen = null;
    document.documentElement.classList.toggle('marking', on);
    document.documentElement.classList.remove('drawing');
    window.getSelection().removeAllRanges();
    if (!on) window.vnSetStamps([]);
  };
  window.vnDraw = function (on) {
    pen = on ? { c: INKS[0] } : null;
    choose(-1);
    document.documentElement.classList.toggle('drawing', on);
  };
  window.vnStamps = function () { return JSON.stringify(stamps); };
  window.vnSetStamps = function (list) {
    var old = stamps;
    stamps = list; chosen = -1;
    old.concat(list).map(function (s) { return s.p; }).filter(function (p, i, all) { return all.indexOf(p) === i; }).forEach(drawStamps);
  };
  // A new mark lands in the middle of what is in sight, on the page that is there. a: its width for a height of 1.
  window.vnStampAdd = function (s) {
    var mid = window.innerHeight * 0.45, page = pages[0];
    pages.forEach(function (p) { if (boxOf(p).top < mid) page = p; });
    var box = boxOf(page), fit = Math.min(1, window.innerWidth / box.width);
    s.p = +page.getAttribute('data-page');
    s.c = s.c || INKS[0];
    if (s.t === 'text') { s.s *= fit; s.w = 0.02; s.h = s.s * 1.25 * shapeOf(page); }
    else { s.w *= fit; if (s.k) s.k *= fit; s.h = s.w / s.a * shapeOf(page); }
    delete s.a;
    s.x = Math.max(0, Math.min(1 - s.w, (window.innerWidth / 2 - box.left) / box.width - s.w / 2));
    s.y = Math.max(0, Math.min(1 - s.h, (mid - box.top) / box.height - s.h / 2));
    stamps.push(s);
    choose(stamps.length - 1);
    if (s.t === 'text') {
      var words = page.querySelector('.stamp.chosen'), wide = words.offsetWidth / page.offsetWidth, high = words.offsetHeight / page.offsetHeight;
      s.x = Math.max(0, Math.min(1 - wide, s.x - wide / 2));
      s.y = Math.max(0, Math.min(1 - high, s.y));
      drawStamps(s.p);
    }
    send('stamped');
  };
  var hold = null;
  document.addEventListener('pointerdown', function (e) {
    if (!marking || hold || !e.isPrimary) return;
    // The browser moves a touch to a button near it. What lies exactly below the finger counts here, so that a small
    // mark between its buttons can still be taken hold of.
    var below = document.elementFromPoint(e.clientX, e.clientY) || e.target, page = below.closest('.pdf-page');
    if (pen && page) {
      var b = boxOf(page), live = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      live.setAttribute('class', 'live');
      live.setAttribute('viewBox', '0 0 ' + b.width + ' ' + b.height);
      live.innerHTML = '<polyline fill="none" stroke="#' + pen.c + '" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>';
      page.appendChild(live);
      hold = { pen: true, page: page, box: b, live: live, points: [e.clientX - b.left, e.clientY - b.top] };
      return;
    }
    var box = below.closest('.stamp');
    if (!box) { hold = null; return; }
    var i = +box.getAttribute('data-i'), s = stamps[i], name = below.tagName === 'BUTTON' ? below.className : '';
    if (name === 'off') { stamps.splice(i, 1); chosen = -1; drawStamps(s.p); send('stamped'); return; }
    if (name === 'ink') { s.c = INKS[(INKS.indexOf(s.c) + 1) % INKS.length]; drawStamps(s.p); send('stamped'); return; }
    if (i !== chosen) choose(i);
    page = pageElement(s.p);
    var own = page.querySelector('.stamp[data-i="' + i + '"]');
    hold = { stamp: s, size: name === 'size', box: boxOf(page), x: e.clientX, y: e.clientY, was: JSON.parse(JSON.stringify(s)),
      w: own.offsetWidth / page.offsetWidth, h: own.offsetHeight / page.offsetHeight };
  }, true);
  document.addEventListener('pointermove', function (e) {
    if (!hold || !e.isPrimary) return;
    if (hold.pen) {
      var p = hold.points, x = e.clientX - hold.box.left, y = e.clientY - hold.box.top;
      if (Math.abs(x - p[p.length - 2]) + Math.abs(y - p[p.length - 1]) < 1.5) return;
      p.push(x, y);
      hold.live.firstChild.setAttribute('points', p.join(' '));
      return;
    }
    var s = hold.stamp, was = hold.was, dx = (e.clientX - hold.x) / hold.box.width, dy = (e.clientY - hold.y) / hold.box.height;
    hold.moved = hold.moved || Math.abs(e.clientX - hold.x) + Math.abs(e.clientY - hold.y) > 3;
    if (hold.size) {
      var k = Math.max(0.15, Math.min((1 - was.x) / hold.w, (1 - was.y) / hold.h, Math.max(1 + dx / hold.w, 1 + dy / hold.h)));
      if (s.t === 'text') s.s = was.s * k; else { s.w = was.w * k; s.h = was.h * k; if (was.k) s.k = was.k * k; }
    } else {
      s.x = Math.max(0, Math.min(1 - hold.w, was.x + dx));
      s.y = Math.max(0, Math.min(1 - hold.h, was.y + dy));
    }
    var el = pageElement(s.p).querySelector('.stamp.chosen');
    el.style.left = s.x * 100 + '%'; el.style.top = s.y * 100 + '%';
    if (s.t === 'text') el.style.fontSize = s.s * parseFloat(pageElement(s.p).getAttribute('data-w')) * 96 / 25.4 + 'px';
    else { el.style.width = s.w * 100 + '%'; el.style.height = s.h * 100 + '%'; }
  }, true);
  function letGo() {
    var h = hold;
    hold = null;
    if (!h) return;
    if (!h.pen) { if (h.moved) send('stamped'); return; }
    h.live.remove();
    var l = 1, t = 1, r = 0, b = 0, i, fx = [], k = 2.2 / h.box.width, wide = shapeOf(h.page);
    for (i = 0; i < h.points.length; i += 2) {
      var x = h.points[i] / h.box.width, y = h.points[i + 1] / h.box.height;
      fx.push(x, y);
      l = Math.min(l, x); r = Math.max(r, x); t = Math.min(t, y); b = Math.max(b, y);
    }
    // Room for the thickness of the line, so that a straight one can be taken hold of as well.
    l -= k * 2; r += k * 2; t -= k * 2 * wide; b += k * 2 * wide;
    for (i = 0; i < fx.length; i += 2) { fx[i] = +((fx[i] - l) / (r - l)).toFixed(4); fx[i + 1] = +((fx[i + 1] - t) / (b - t)).toFixed(4); }
    stamps.push({ p: +h.page.getAttribute('data-page'), t: 'ink', c: pen ? pen.c : INKS[0], x: l, y: t, w: r - l, h: b - t, k: k, l: [fx] });
    drawStamps(+h.page.getAttribute('data-page'));
    send('stamped');
  }
  document.addEventListener('pointerup', letGo, true);
  document.addEventListener('pointercancel', function () { if (hold && hold.pen) { hold.live.remove(); hold = null; } else letGo(); }, true);
  document.addEventListener('click', function (e) {
    if (!marking) return;
    e.preventDefault();
    e.stopPropagation();
    if (!pen && !e.target.closest('.stamp')) choose(-1);
  }, true);

  document.addEventListener('click', function (e) {
    if (e.defaultPrevented || e.target.closest('a,input,button')) return;
    if (window.getSelection().toString()) return;
    var id = markAt(e.clientX, e.clientY);
    if (id !== null) send('mark', { i: id });
    else send('tap');
  });

  // Paged documents (PDF): the app prepares only the pages near the reader. The page says which it needs.
  var isBook = config.paged === 'sheet';
  var pages = config.paged && !isBook ? Array.prototype.slice.call(document.querySelectorAll('[data-page]')) : [];
  var near = '', KEEP = 4;
  function pageAt(y) {
    var lo = 0, hi = pages.length - 1;
    while (lo < hi) { var mid = (lo + hi) >> 1; if (boxOf(pages[mid]).bottom > y) hi = mid; else lo = mid + 1; }
    return lo;
  }
  function askPages() {
    if (!pages.length || !window.innerHeight) return;
    var from = Math.max(0, pageAt(0) - 1), to = Math.min(pages.length - 1, pageAt(window.innerHeight) + 1);
    var key = from + '-' + to;
    if (key === near) return;
    near = key;
    if (config.paged === 'original') {
      // Drawn pages are large. Those far away are let go, which keeps memory level in a file of any length.
      pages.forEach(function (p, i) {
        if (i >= from - KEEP && i <= to + KEEP) return;
        if (!p.hasAttribute('data-ready')) return;
        var img = p.querySelector(':scope > img'), layer = p.querySelector('.pdf-text') || p.querySelector('.flow-body');
        if (img) { img.removeAttribute('src'); img.className = ''; }
        layer.textContent = '';
        p.removeAttribute('data-ready');
      });
    }
    send('pages', { from: from + 1, to: to + 1 });
  }
  window.vnPageImage = function (n, src) {
    var img = pageElement(n) && pageElement(n).querySelector('img');
    if (!img) return;
    // The page number stays until the picture is there to take its place.
    img.onload = function () { img.className = 'drawn'; };
    img.src = src;
  };
  var ruler;
  window.vnPageText = function (n, words) {
    var page = pageElement(n), layer = page && page.querySelector('.pdf-text');
    if (!layer) return;
    ruler = ruler || document.createElement('canvas').getContext('2d');
    ruler.font = '100px sans-serif';
    var w = parseFloat(page.getAttribute('data-w')) * 96 / 25.4, h = parseFloat(page.getAttribute('data-h')) * 96 / 25.4;
    var all = document.createDocumentFragment();
    words.forEach(function (word) {
      // word: text, left, top, width, height in fractions of the page, 1 at the end of a line
      var span = document.createElement('span'), size = word[4] * h, natural = ruler.measureText(word[0]).width * size / 100;
      span.textContent = word[0] + (word[5] ? '\n' : ' ');
      span.style.cssText = 'left:' + (word[1] * 100).toFixed(3) + '%;top:' + (word[2] * 100).toFixed(3) + '%;font-size:' + size.toFixed(2) + 'px'
        + (natural > 0 ? ';transform:scaleX(' + (word[3] * w / natural).toFixed(4) + ')' : '');
      all.appendChild(span);
    });
    layer.textContent = '';
    layer.appendChild(all);
    page.setAttribute('data-ready', '');
    repaintSoon();
  };
  window.vnPageFlow = function (n, html) {
    var page = pageElement(n);
    if (!page || page.hasAttribute('data-ready')) return;
    var body = page.querySelector('.flow-body'), above = boxOf(page).bottom < 0, height = page.offsetHeight;
    body.innerHTML = html;
    page.setAttribute('data-ready', '');
    // A page filled in above the reader must not push the text they are reading. The browser's own correction is off
    // for these pages (reader.css), because the two together moved the text twice.
    if (above) window.scrollBy(0, page.offsetHeight - height);
    if (goal && goal.page === n) scrollToPage(n, goal.part);
    near = '';
    askPages();
    repaintSoon();
  };
  // A slide after its text was changed. One that is not filled in yet gets the new text when its turn comes.
  window.vnPageAgain = function (n, html) {
    var page = pageElement(n);
    if (!page || !page.hasAttribute('data-ready')) return;
    page.querySelector('.flow-body').innerHTML = html;
    repaintSoon();
  };
  // The place asked for. A page that is not filled in yet has the wrong height, so the place is taken again once it
  // is, unless the reader has moved on by then.
  var goal = null;
  function scrollToPage(n, part) {
    var box = boxOf(pageElement(n));
    window.scrollTo(0, box.top + window.scrollY - topInset() - 8 + part * box.height);
  }
  window.vnGoPage = function (n, part) {
    var page = pageElement(n);
    if (!page) return;
    if (isBook) { showSheet(n); return; }
    goal = page.hasAttribute('data-ready') ? null : { page: n, part: part || 0 };
    scrollToPage(n, part || 0);
    askPages();
  };
  ['touchstart', 'wheel'].forEach(function (e) { window.addEventListener(e, function () { goal = null; }, { passive: true }); });

  // Find. Matches on the pages at hand are painted; the app counts the matches of the whole document.
  var find = null;
  function paintFind() {
    var all = [], now = [];
    if (find) {
      var needle = flat(find.query).toLowerCase();
      var roots = config.paged ? Array.prototype.slice.call(document.querySelectorAll('[data-page][data-ready]')) : [document.body];
      if (needle) roots.forEach(function (root) {
        var index = indexOf(root), text = index.text.toLowerCase(), k = 0, n = +root.getAttribute('data-page') || 0;
        for (var i = text.indexOf(needle); i >= 0; i = text.indexOf(needle, i + needle.length)) {
          var a = toNode(index, i, false), b = toNode(index, i + needle.length, true), r = document.createRange();
          r.setStart(a.node, a.offset); r.setEnd(b.node, b.offset);
          all.push(r);
          if (isBook ? n === find.page && !now.length && a.node.parentNode.closest('[data-row="' + find.at + '"]') : n === find.page && k === find.at) now.push(r);
          k++;
        }
      });
    }
    paint('vn-find', all);
    if (find || !wanted) paint('vn-find-now', now);
    if (find && now.length && find.scroll) {
      find.scroll = false;
      var box = rangeBox(now[0]);
      if (box.top < topInset() + 16 || box.bottom > window.innerHeight * 0.7)
        window.scrollTo(0, box.top + window.scrollY - topInset() - window.innerHeight * 0.25);
    }
    return all.length;
  }
  // page 0 and at n: the nth match of a document without pages. In a workbook, page is the sheet and at the row.
  // Returns the number of matches at hand.
  window.vnFind = function (query, page, at) {
    find = query ? { query: query, page: page, at: at, scroll: true } : null;
    if (find && isBook) goRow(page, at);
    else if (find && page && config.paged && !pageElement(page).hasAttribute('data-ready')) window.vnGoPage(page);
    return paintFind();
  };

  // Workbooks: one sheet shows at a time, holding a run of its rows. More are asked for as the reader nears an end.
  var active = null, waiting = false, CHUNK = 80;
  function sheetState(el) {
    if (!el.vn) el.vn = { first: +el.getAttribute('data-first'), count: +el.getAttribute('data-rows'), from: -1, to: -1, scroll: [0, 0] };
    return el.vn;
  }
  function showSheet(n) {
    var el = pageElement(n);
    if (!el || el === active) return;
    if (active) { sheetState(active).scroll = [window.scrollX, window.scrollY]; active.hidden = true; }
    active = el;
    el.hidden = false;
    Array.prototype.forEach.call(document.querySelectorAll('.tabs button'), function (b) {
      var on = +b.getAttribute('data-tab') === n;
      b.setAttribute('aria-selected', on);
      if (on) b.parentNode.scrollLeft = b.offsetLeft - (b.parentNode.clientWidth - b.offsetWidth) / 2;
    });
    var s = sheetState(el);
    waiting = false;
    if (s.from < 0) loadRows(s.first, s.first + CHUNK);
    window.scrollTo(s.scroll[0], s.scroll[1]);
    pinFirst(el);
  }
  // The first column stays in sight when it leaves room for the rest.
  function pinFirst(el) {
    var table = el.querySelector('table'), col = table && table.querySelector('col');
    if (table) table.classList.toggle('pin', parseFloat(col.style.width) * parseFloat(getComputedStyle(table).fontSize) <= document.documentElement.clientWidth * 0.42 && table.querySelectorAll('col').length > 2);
  }
  function loadRows(from, to) {
    var s = sheetState(active);
    from = Math.max(s.first, from); to = Math.min(s.count, to);
    if (waiting || from >= to) return;
    waiting = true;
    send('rows', { s: +active.getAttribute('data-page'), from: from, to: to });
  }
  function moreRows() {
    if (!active || waiting) return;
    var s = sheetState(active), body = active.querySelector('.rows');
    if (!body || s.to < 0) return;
    var box = body.getBoundingClientRect();
    if (s.to < s.count && box.bottom < window.innerHeight * 2.5) loadRows(s.to, s.to + CHUNK);
    else if (s.from > s.first && box.top > -window.innerHeight) loadRows(s.from - CHUNK, s.from);
  }
  window.vnRows = function (n, from, to, html) {
    waiting = false;
    var el = pageElement(n), s = sheetState(el), body = el.querySelector('.rows');
    if (!body) return;
    if (s.to >= 0 && from === s.to) { body.insertAdjacentHTML('beforeend', html); s.to = to; }
    else if (s.to >= 0 && to === s.from) {
      var height = body.offsetHeight;
      body.insertAdjacentHTML('afterbegin', html);
      s.from = from;
      if (el === active) window.scrollBy(0, body.offsetHeight - height);
    } else { body.innerHTML = html; s.from = from; s.to = to; }
    el.setAttribute('data-ready', '');
    if (el === active) {
      if (s.goal !== undefined) { var g = s.goal; s.goal = undefined; goRow(n, g); }
      moreRows();
    }
    repaintSoon();
  };
  // The rows in the page after a cell was changed. Other sheets take theirs again when they are shown.
  window.vnRowsAgain = function () {
    Array.prototype.forEach.call(document.querySelectorAll('.sheet'), function (el) {
      if (el !== active) { var s = sheetState(el); s.from = s.to = -1; }
    });
    var now = sheetState(active), from = now.from, to = now.to;
    now.from = now.to = -1;
    waiting = false;
    loadRows(from, to);
  };
  function goRow(n, row) {
    showSheet(n);
    var s = sheetState(active), at = active.querySelector('[data-row="' + row + '"]');
    if (!at) {
      if (row < s.first || row >= s.count) return;
      s.goal = row;
      waiting = false;
      loadRows(row - 20, row + CHUNK);
      return;
    }
    var box = at.getBoundingClientRect();
    if (box.top < topInset() + 100 || box.bottom > window.innerHeight * 0.7) window.scrollTo(window.scrollX, box.top + window.scrollY - topInset() - window.innerHeight * 0.25);
    if (find) find.scroll = true;
  }
  if (isBook) {
    document.addEventListener('click', function (e) {
      var tab = e.target.closest('.tabs button');
      if (tab) { e.preventDefault(); showSheet(+tab.getAttribute('data-tab')); return; }
      var row = e.target.closest('.grid [data-row]');
      if (row && !editing && !window.getSelection().toString()) {
        e.preventDefault();
        var id = markAt(e.clientX, e.clientY);
        if (id !== null) send('mark', { i: id });
        else send('row', { s: +active.getAttribute('data-page'), r: +row.getAttribute('data-row') });
      }
    }, true);
    var tabs = document.querySelector('.tabs');
    if (tabs) document.documentElement.style.setProperty('--tabs', tabs.offsetHeight + 'px');
  }

  // Scales the pages to the screen width. The WebView can report a width of 0 before its first layout, so fitting
  // waits for a real width. Page width comes from the document, not the DOM.
  function fit() {
    var desk = document.querySelector('.desk');
    if (!desk) return;
    var w = document.documentElement.clientWidth || window.innerWidth;
    if (!w) { setTimeout(fit, 100); return; }
    var pagePx = parseFloat(desk.getAttribute('data-page-width-mm')) * 96 / 25.4;
    if (!pagePx) return;
    desk.style.zoom = deskZoom = Math.min(1, (w - 16) / pagePx);
    var first = desk.querySelector('.page');
    var shown = first ? first.getBoundingClientRect().width / (parseFloat(first.style.width) * 96 / 25.4) : deskZoom;
    deskScale = Math.abs(shown - 1) < Math.abs(shown - deskZoom) ? deskZoom : 1;
    // What is pressed on a page keeps its size on the screen.
    document.documentElement.style.setProperty('--un', 1 / deskZoom);
  }
  // The app reports, in dp, how much of the page its bars cover, so text at rest sits clear of them. The values are
  // scaled by the ratio of CSS pixels to dp in case the WebView ever zooms the page.
  window.vnChrome = function (top, bottom, widthDp) {
    var k = widthDp > 0 ? document.documentElement.clientWidth / widthDp : 1;
    if (!(k > 0.3 && k < 3)) k = 1;
    var r = document.documentElement.style;
    r.setProperty('--vn-top', (top * k) + 'px');
    r.setProperty('--vn-bottom', (bottom * k) + 'px');
    fit();
    askPages();
  };

  // Another size for the text. The line at the top stays where it is, because everything above it changes its height.
  window.vnTextSize = function (px) {
    var y = topInset() + 12, x = document.documentElement.clientWidth / 2, at = null;
    if (window.scrollY > 4)
      for (var d = 0; d < 120 && !at; d += 12) {
        var el = document.elementFromPoint(x, y + d);
        at = el && el.closest('.reading p,.reading li,.reading h1,.reading h2,.reading h3,.reading tr,.reading pre,.reading img,.card,[data-row]');
      }
    var was = at && at.getBoundingClientRect(), part = was && Math.max(0, Math.min(1, (y - was.top) / Math.max(1, was.height)));
    document.documentElement.style.setProperty('--read-size', px + 'px');
    if (at) {
      var now = at.getBoundingClientRect();
      window.scrollBy(0, now.top + part * now.height - (was.top + part * was.height));
    }
    if (active) pinFirst(active);
    near = '';
    paintMarks();
    askPages();
    moreRows();
  };

  // Contents: the headings of the document, and a jump that lands just below the top bar.
  function heads() {
    return Array.prototype.slice.call(document.querySelectorAll('main h1,main h2,main h3,.page h1,.page h2,.page h3,body > h1,body > h2,body > h3'));
  }
  window.vnHeadings = function () {
    return JSON.stringify(heads().map(function (h) { return [+h.tagName[1], h.textContent.trim().slice(0, 120)]; }));
  };
  window.vnGoHeading = function (i) {
    var h = heads()[i];
    if (h) window.scrollTo(0, boxOf(h).top + window.scrollY - topInset() - 8);
  };

  // Reading position from 0 to 1. In a paged document it counts pages, so it means the same place in both views and
  // does not move as pages are filled in.
  function position() {
    var max = document.documentElement.scrollHeight - window.innerHeight;
    if (isBook) {
      if (!active) return 0;
      var s = sheetState(active), y0 = topInset() + 60, rows = active.querySelectorAll('.rows > [data-row]'), lo = 0, hi = rows.length - 1;
      while (lo < hi) { var mid = (lo + hi) >> 1; if (rows[mid].getBoundingClientRect().bottom > y0) hi = mid; else lo = mid + 1; }
      var seen = s.to >= s.count && window.scrollY >= max - 2 ? 1 : rows.length ? (+rows[lo].getAttribute('data-row') - s.first) / Math.max(1, s.count - s.first) : 0;
      return (+active.getAttribute('data-page') - 1 + Math.min(seen, 1)) / document.querySelectorAll('.sheet').length;
    }
    if (max <= 0 || window.scrollY >= max - 2) return 1;
    if (!pages.length) return window.scrollY / max;
    var y = topInset() + 8, i = pageAt(y), box = boxOf(pages[i]);
    return Math.min(1, (i + Math.max(0, Math.min(1, (y - box.top) / Math.max(1, box.height)))) / pages.length);
  }
  window.vnScrollTo = function (f) {
    if (isBook) {
      var total = document.querySelectorAll('.sheet').length, place = Math.min(total - 0.0001, Math.max(0, f) * total), n = Math.floor(place);
      showSheet(n + 1);
      if (active && place - n > 0.002) { var st = sheetState(active); goRow(n + 1, st.first + Math.round((place - n) * (st.count - st.first))); }
      return;
    }
    if (f > 0.01) showPlace(6);
    if (!pages.length) {
      var room = document.documentElement.scrollHeight - window.innerHeight;
      // A file that nearly fits the screen always opens at its first line.
      window.scrollTo(0, room < window.innerHeight / 2 ? 0 : f * room);
      return;
    }
    if (f <= 0) { askPages(); return; }
    var at = Math.min(pages.length - 0.001, f * pages.length), page = Math.floor(at);
    window.vnGoPage(page + 1, at - page);
  };
  // One stroke of the highlighter on the line where the reader stopped. Pages sent later are waited for.
  function showPlace(tries) {
    setTimeout(function () {
      if (window.scrollY < 40) return;
      var y = topInset(), all = document.querySelectorAll('.reading p,.reading li,.reading h1,.reading h2,.reading h3');
      for (var i = 0; i < all.length; i++) {
        var box = all[i].getBoundingClientRect(), top = box.top;
        if (top > window.innerHeight * 0.6) break;
        // A heading cut by the top bar comes down into view whole.
        if (/^H/.test(all[i].tagName) && top < y && box.bottom > y) { window.scrollBy(0, top - y - 8); top = y; }
        if (top < y || !all[i].textContent.trim()) continue;
        var place = all[i];
        place.classList.add('vn-place');
        setTimeout(function () { place.classList.remove('vn-place'); }, 2800);
        return;
      }
      if (tries > 0) showPlace(tries - 1);
    }, 250);
  }
  var idle, busy;
  window.addEventListener('scroll', function () {
    if (!busy) busy = setTimeout(function () { busy = 0; askPages(); moreRows(); }, 80);
    clearTimeout(idle);
    idle = setTimeout(function () {
      var f = position();
      send('progress', { f: +f.toFixed(4), page: pages.length ? Math.min(pages.length, Math.floor(f * pages.length) + 1) : 0 });
    }, 400);
  }, { passive: true });
  window.addEventListener('resize', function () { fit(); near = ''; askPages(); });
  window.addEventListener('load', fit);
  fit();
  if (isBook) showSheet(1);
  paintMarks();
  // Tell the app the page is ready, independent of the WebView's own load events.
  window.addEventListener('load', function () { setTimeout(function () { send('ready'); askPages(); }, 0); });
})();

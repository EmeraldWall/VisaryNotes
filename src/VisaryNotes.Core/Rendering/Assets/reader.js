// The script of every page the app shows. The app calls the vn* functions; the page answers with messages.
// window.vnConfig is set before this script: highlights, taskBoxes, paged ("original", "flow" or absent), colours.
(function () {
  'use strict';
  var config = window.vnConfig || {};

  // Messages go out as one visary://msg navigation holding a JSON list. A second navigation started before the
  // first is handled replaces it, so messages wait for each other instead of getting lost.
  var queue = [], sending = false;
  function send(kind, args) {
    var m = args || {};
    m.k = kind;
    queue.push(m);
    if (!sending) { sending = true; setTimeout(flush, 0); }
  }
  function flush() {
    if (!queue.length) { sending = false; return; }
    var batch = JSON.stringify(queue);
    queue = [];
    if (window.vnSink) window.vnSink(batch);
    else window.location.href = 'visary://msg?d=' + encodeURIComponent(batch);
    setTimeout(flush, 40);
  }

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
      Array.prototype.forEach.call(r.getClientRects(), function (b) {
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
      var boxes = ranges[i].range.getClientRects();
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
    var box = hit.range.getBoundingClientRect();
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
      // A tap beside the text of a list item or a table cell means its paragraph.
      var box = e.target.closest('li,td,th,dt,dd');
      p = box && box.querySelector('[data-p]');
    }
    if (p) send('edit', { p: +p.getAttribute('data-p') });
  }
  document.addEventListener('click', function (e) {
    if (!editing || e.target.closest('.tabs')) return;
    e.preventDefault();
    e.stopPropagation();
    editAt(e);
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
    while (lo < hi) { var mid = (lo + hi) >> 1; if (pages[mid].getBoundingClientRect().bottom > y) hi = mid; else lo = mid + 1; }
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
    var body = page.querySelector('.flow-body'), above = page.getBoundingClientRect().bottom < 0, height = page.offsetHeight;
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
  // The place asked for. A page that is not filled in yet has the wrong height, so the place is taken again once it
  // is, unless the reader has moved on by then.
  var goal = null;
  function scrollToPage(n, part) {
    var box = pageElement(n).getBoundingClientRect();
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
      var box = now[0].getBoundingClientRect();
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
      if (row && !window.getSelection().toString()) {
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
    if (pagePx) desk.style.zoom = Math.min(1, (w - 16) / pagePx);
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

  // Contents: the headings of the document, and a jump that lands just below the top bar.
  function heads() {
    return Array.prototype.slice.call(document.querySelectorAll('main h1,main h2,main h3,.page h1,.page h2,.page h3,body > h1,body > h2,body > h3'));
  }
  window.vnHeadings = function () {
    return JSON.stringify(heads().map(function (h) { return [+h.tagName[1], h.textContent.trim().slice(0, 120)]; }));
  };
  window.vnGoHeading = function (i) {
    var h = heads()[i];
    if (h) window.scrollTo(0, h.getBoundingClientRect().top + window.scrollY - topInset() - 8);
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
    var y = topInset() + 8, i = pageAt(y), box = pages[i].getBoundingClientRect();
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

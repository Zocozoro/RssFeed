'use strict';

const $ = id => document.getElementById(id);
const DURATIONS = [['1', '24 hours'], ['7', '7 days'], ['30', '30 days'], ['90', '90 days'], ['date', 'Pick a date'], ['forever', 'Forever']];

let state = { feeds: [], mutes: [] };
let view = { type: 'all' };        // all | feed | folder | mutes
let next = null;                   // cursor for "Show more"
let latest = 0;                    // ignores answers that arrive after a newer request
let editing = null;                // mute or feed being edited in a dialog

// ---- Helpers ----

// Feed text only ever goes in as text nodes, never as HTML.
function h(tag, props = {}, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k in el) el[k] = v;
    else if (v != null) el.setAttribute(k, v);
  }
  el.append(...children.flat().filter(c => c != null && c !== false));
  return el;
}

async function api(method, path, body) {
  let res;
  try {
    res = await fetch('/api' + path, {
      method,
      headers: body ? { 'Content-Type': 'application/json' } : {},
      body: body && JSON.stringify(body),
    });
  } catch { throw new Error("Can't reach the app. Is it still running?"); }
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
  if (!res.ok) throw new Error(data?.error ?? 'Something went wrong.');
  return data;
}

let toastTimer;
let undoable = [];                 // articles marked read since the toast appeared
function toast(message, undo = false) {
  if (!undo) undoable = [];
  $('toast-text').textContent = message;
  $('undo').hidden = !undo;
  $('toast').hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { $('toast').hidden = true; undoable = []; }, undo ? 7000 : 5000);
}

// Runs a button's work with the button disabled, and reports any failure.
async function busy(button, label, work) {
  const text = button.textContent;
  button.disabled = true;
  if (label) button.textContent = label;
  try { return await work(); }
  catch (e) { toast(e.message); }
  finally { button.disabled = false; button.textContent = text; }
}

const plural = (n, word) => `${n.toLocaleString()} ${word}${n === 1 ? '' : 's'}`;
const feedOf = id => state.feeds.find(f => f.id === id);
const shortDate = d => d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric' });

function dayLabel(date) {
  const start = d => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const days = Math.round((start(new Date()) - start(date)) / 864e5);
  return days <= 0 ? 'Today' : days === 1 ? 'Yesterday' : date.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' });
}

function timeLeft(mute) {
  if (!mute.until) return 'Muted forever';
  const end = new Date(mute.until);
  if (!mute.active) return `Ended ${shortDate(end)}`;
  const hours = (end - Date.now()) / 36e5;
  const left = hours < 1 ? 'less than an hour' : hours < 48 ? plural(Math.round(hours), 'hour') : plural(Math.round(hours / 24), 'day');
  return `Ends ${shortDate(end)}, ${left} left`;
}

// ---- Loading ----

function query() {
  return {
    feed: view.type === 'feed' ? view.id : null,
    folder: view.type === 'folder' ? view.name : null,
    unread: $('unread').checked,
    search: $('search').value.trim() || null,
  };
}

async function loadState() {
  state = await api('GET', '/state');
  if (view.type === 'feed' && !feedOf(view.id)) view = { type: 'all' };
  renderNav();
}

async function loadArticles(more = false) {
  const mine = ++latest;
  const q = query();
  const params = new URLSearchParams();
  if (q.feed) params.set('feed', q.feed);
  if (q.folder !== null) params.set('folder', q.folder);
  if (q.unread) params.set('unread', 'true');
  if (q.search) params.set('q', q.search);
  if (more && next) params.set('cursor', next);
  const page = await api('GET', '/articles?' + params);
  if (mine !== latest) return;
  next = page.next;
  renderArticles(page, more);
}

async function reload() {
  try {
    await loadState();
    if (view.type === 'mutes') { latest++; renderMutes(); }
    else await loadArticles();
  } catch (e) { toast(e.message); }
}

function go(to) {
  view = to;
  $('search').value = '';
  closeMenu();
  scrollTo(0, 0);
  reload();
}

// ---- Sidebar ----

// Folders start closed; the ones opened are remembered in this browser.
const openFolders = new Set(JSON.parse(localStorage.getItem('openFolders') ?? '[]'));
function setFolder(name, open) {
  if (open) openFolders.add(name); else openFolders.delete(name);
  localStorage.setItem('openFolders', JSON.stringify([...openFolders]));
}
const folderLabel = name => name || 'Other feeds';

function renderNav() {
  const total = state.feeds.reduce((n, f) => n + f.unread, 0);
  const item = (label, to, count, error) => {
    const current = to.type === view.type && to.id === view.id && to.name === view.name;
    return h('button', { className: 'item', onclick: () => go(to), 'aria-current': current ? 'page' : null, title: label },
      h('span', {}, label),
      error && h('span', { className: 'warn', title: error, 'aria-label': 'Has a problem' }, '!'),
      count > 0 && h('span', { className: 'count' }, count.toLocaleString()));
  };
  const feedItem = f => item(f.title, { type: 'feed', id: f.id }, f.unread, f.error);
  const folders = [...new Set(state.feeds.map(f => f.folder).filter(Boolean))].sort((a, b) => a.localeCompare(b));
  const loose = state.feeds.some(f => !f.folder);

  const folder = name => {
    const inside = state.feeds.filter(f => f.folder === name);
    const open = openFolders.has(name);
    const failing = inside.filter(f => f.error).length;
    const toggle = h('button', {
      className: 'toggle', 'aria-expanded': String(open), 'aria-label': `Feeds in ${folderLabel(name)}`, onclick: () => {
        setFolder(name, !open);
        renderNav();
        document.querySelector(`.toggle[data-folder="${CSS.escape(name)}"]`)?.focus();
      },
    });
    toggle.dataset.folder = name;
    return h('div', { className: 'folder' },
      h('div', { className: 'folder-row' }, toggle,
        item(folderLabel(name), { type: 'folder', name }, inside.reduce((n, f) => n + f.unread, 0), !open && failing ? `${plural(failing, 'feed')} with a problem` : null)),
      open && h('div', { className: 'inside' }, inside.map(feedItem)));
  };

  $('nav').replaceChildren(
    item('All articles', { type: 'all' }, total),
    item('Muted words', { type: 'mutes' }, state.mutes.filter(m => m.active).length),
    h('div', { className: 'group' }, folders.length ? [...folders, ...(loose ? [''] : [])].map(folder) : state.feeds.map(feedItem)));
  $('folders').replaceChildren(...folders.map(value => h('option', { value })));
  document.title = total ? `(${total}) Feeds` : 'Feeds';

  const feed = view.type === 'feed' ? feedOf(view.id) : null;
  $('title').textContent = feed?.title ?? { all: 'All articles', mutes: 'Muted words', folder: folderLabel(view.name) }[view.type];
  $('tools').hidden = view.type === 'mutes';
  $('feed-bar').hidden = !feed;
  if (feed) $('feed-bar').replaceChildren(...[
    feed.error && h('span', { className: 'problem' }, feed.error),
    h('span', {}, feed.lastFetched ? `Checked ${new Date(feed.lastFetched).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}` : 'Not checked yet'),
    h('button', { className: 'text', onclick: () => openFeed(feed) }, 'Edit'),
    h('button', { className: 'text', onclick: () => unfollow(feed) }, 'Unfollow'),
  ].filter(Boolean));
}

async function unfollow(feed) {
  if (!confirm(`Unfollow ${feed.title}? Its articles will be removed too.`)) return;
  try { await api('DELETE', '/feeds/' + feed.id); go({ type: 'all' }); } catch (e) { toast(e.message); }
}

// ---- Articles ----

let lastDay = null;
function renderArticles(page, more) {
  const rows = [];
  if (!more) lastDay = null;
  for (const a of page.items) {
    const day = dayLabel(new Date(a.published));
    if (day !== lastDay) rows.push(h('h2', { className: 'day' }, lastDay = day));
    rows.push(articleRow(a));
  }
  if (more) $('content').append(...rows);
  else $('content').replaceChildren(...(rows.length ? rows : [emptyState(page.hidden)]));
  $('more').hidden = !page.next;
  $('hidden-note').hidden = !page.hidden;
  $('hidden-note').textContent = `${plural(page.hidden, 'article')} hidden by your muted words`;
}

async function setRead(a, read) {
  if (a.read === read) return;
  await api('PATCH', '/articles/' + a.id, { read });
  a.read = read;
  const feed = feedOf(a.feedId);
  if (feed) feed.unread += read ? -1 : 1;
  renderNav();
}

// The big button: with "Unread only" on, the whole article goes away, so the next one is ready to click.
async function markRead(a, row) {
  try {
    await setRead(a, true);
    paint(a, row);
    undoable.push([a, row]);
    toast(`${plural(undoable.length, 'article')} marked read`, true);
    const hadFocus = row.contains(document.activeElement) || document.activeElement === document.body;
    if ($('unread').checked) { row.hidden = true; tidyDays(); }
    if (hadFocus) nextUnread(row)?.focus({ preventScroll: true });
    if ($('unread').checked) await topUp();
  } catch (e) { toast(e.message); }
}

async function undoRead() {
  const items = undoable;
  $('toast').hidden = true;
  undoable = [];
  try {
    for (const [a, row] of items) { await setRead(a, false); paint(a, row); row.hidden = false; }
    // The list may have been redrawn since, in which case these rows are no longer on the page.
    if (items.some(([, row]) => !row.isConnected)) await reload(); else tidyDays();
  } catch (e) { toast(e.message); }
}

function nextUnread(row) {
  for (let el = row.nextElementSibling; el; el = el.nextElementSibling)
    if (!el.hidden && el.matches('article:not(.read)')) return el.querySelector('.mark');
  return null;
}

// Hides day headings that have nothing left under them.
function tidyDays() {
  let day = null;
  for (const el of $('content').children) {
    if (el.matches('.day')) { day = el; day.hidden = true; }
    else if (!el.hidden && day) day.hidden = false;
  }
}

let toppingUp = false;
async function topUp() {
  const left = $('content').querySelectorAll('article:not([hidden])').length;
  if (next && left < 15) {
    if (toppingUp) return;
    toppingUp = true;
    try { await loadArticles(true); } finally { toppingUp = false; }
  } else if (!left) await reload();
}

function paint(a, row) { row.classList.toggle('read', a.read); }

function articleRow(a) {
  const feed = feedOf(a.feedId);
  const row = h('article', {});
  const opened = () => setRead(a, true).then(() => paint(a, row), e => toast(e.message));
  const image = a.image && h('img', { alt: '', loading: 'lazy', referrerPolicy: 'no-referrer', onerror: e => e.target.remove(), src: a.image });

  row.append(
    h('div', { className: 'words' },
      h('h3', {}, a.link ? h('a', {
        href: a.link, target: '_blank', rel: 'noopener noreferrer',
        onclick: opened, onauxclick: e => { if (e.button === 1) opened(); },
      }, a.title) : a.title),
      h('p', { className: 'meta' }, `${feed?.title ?? 'Removed feed'}, ${new Date(a.published).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}`,
        h('button', { className: 'text unmark', onclick: () => setRead(a, false).then(() => paint(a, row), e => toast(e.message)) }, 'Mark unread')),
      a.summary && h('p', { className: 'summary' }, a.summary)),
    h('div', { className: 'side' }, image,
      h('button', { className: 'mark', 'aria-label': `Mark read: ${a.title}`, onclick: () => markRead(a, row) },
        h('span', { className: 'tick', 'aria-hidden': 'true' }), 'Mark read')));
  paint(a, row);
  return row;
}

function emptyState(hidden) {
  if (!state.feeds.length) return h('div', { className: 'empty' },
    h('h2', {}, 'Bring your feeds over'),
    h('p', {}, 'Coming from Feedly? Export your feeds there as an OPML file, then import it here. Folders come along too.'),
    h('div', { className: 'chips' },
      h('button', { className: 'primary', onclick: () => $('opml-file').click() }, 'Import OPML file'),
      h('button', { onclick: () => openFeed() }, 'Add a feed by address')));

  const [title, text] = $('search').value.trim() ? ['No matches', 'Try a different search.']
    : hidden ? ['Nothing else to show', 'Everything left here is hidden by your muted words.']
    : $('unread').checked ? ["You're all caught up", 'New articles appear here as they come in.']
    : ['No articles yet', 'New articles appear here as they come in.'];
  return h('div', { className: 'empty' }, h('h2', {}, title), h('p', {}, text));
}

// ---- Muted words ----

function renderMutes() {
  $('more').hidden = $('hidden-note').hidden = true;
  if (!state.mutes.length) {
    $('content').replaceChildren(h('div', { className: 'empty' },
      h('h2', {}, 'No muted words'),
      h('p', {}, 'Mute a word and any article mentioning it disappears until the date you choose. After that, articles come back on their own.')));
    return;
  }
  $('content').replaceChildren(...state.mutes.map(m => {
    const list = h('ul', { className: 'redacted', hidden: true });
    const peek = h('button', {
      className: 'text', 'aria-expanded': 'false', onclick: async () => {
        try {
          if (list.hidden) list.replaceChildren(...(await api('GET', `/mutes/${m.id}/hidden`)).map(redactedRow));
          list.hidden = !list.hidden;
          peek.textContent = list.hidden ? "See what's hidden" : 'Close list';
          peek.setAttribute('aria-expanded', String(!list.hidden));
        } catch (e) { toast(e.message); }
      },
    }, "See what's hidden");
    return h('section', { className: m.active ? 'mute' : 'mute ended' },
      h('div', { className: 'top' },
        h('h3', {}, m.phrase),
        m.active && m.matches > 0 && peek,
        h('button', { className: 'text', onclick: () => openMute(m) }, m.active ? 'Change' : 'Mute again'),
        h('button', { className: 'text', onclick: () => removeMute(m) }, m.active ? 'Unmute' : 'Remove')),
      h('p', { className: 'meta' }, [timeLeft(m), m.active && `hiding ${plural(m.matches, 'article')}`, m.headlineOnly && 'headlines only'].filter(Boolean).join(' · ')),
      list);
  }));
}

// Headlines stay blacked out until clicked, so checking a mute doesn't spoil anything.
function redactedRow(a) {
  const bar = h('button', {
    className: 'bar', 'aria-label': 'Hidden headline, select to reveal', title: 'Click to reveal',
    onclick: () => bar.replaceWith(a.link ? h('a', { href: a.link, target: '_blank', rel: 'noopener noreferrer' }, a.title) : a.title),
  }, 'x'.repeat(Math.min(a.title.length, 70)).replace(/x{7}/g, 'xxxxxx '));
  return h('li', {}, bar, h('div', { className: 'meta' }, `${feedOf(a.feedId)?.title ?? 'Removed feed'}, ${shortDate(new Date(a.published))}`));
}

async function removeMute(m) {
  if (m.active && m.matches > 0 && !confirm(`Unmute “${m.phrase}”? ${plural(m.matches, 'hidden article')} will show up again.`)) return;
  try { await api('DELETE', '/mutes/' + m.id); await reload(); } catch (e) { toast(e.message); }
}

const isoDay = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const duration = () => document.querySelector('input[name=duration]:checked').value;

function openMute(mute = null) {
  editing = mute;
  $('mute-form').reset();
  $('mute-form').querySelector('.error').textContent = '';
  $('mute-heading').textContent = mute ? `Mute “${mute.phrase}”` : 'Mute a word';
  $('mute-phrase').value = mute?.phrase ?? '';
  $('mute-phrase').disabled = !!mute;
  $('mute-submit').textContent = mute?.active ? 'Save' : 'Mute';
  $('mute-headline').checked = mute?.headlineOnly ?? false;
  $('mute-until').min = isoDay(new Date());
  const pick = !mute || !mute.active ? '30' : mute.until ? 'date' : 'forever';
  document.querySelector(`input[name=duration][value="${pick}"]`).checked = true;
  $('mute-until').value = pick === 'date' ? isoDay(new Date(mute.until)) : '';
  $('until-row').hidden = pick !== 'date';
  $('mute-dialog').showModal();
  previewMute();
}

function muteInput() {
  const pick = duration();
  let until = null;
  if (pick === 'date') {
    const [y, m, d] = $('mute-until').value.split('-').map(Number);
    if (!y) throw new Error('Pick the date the mute should end.');
    // Untouched, an existing end time is kept to the minute.
    until = editing?.active && editing.until && isoDay(new Date(editing.until)) === $('mute-until').value
      ? new Date(editing.until) : new Date(y, m - 1, d, 23, 59, 59);
  } else if (pick !== 'forever') until = new Date(Date.now() + pick * 864e5);
  return { phrases: $('mute-phrase').value, until: until?.toISOString() ?? null, headlineOnly: $('mute-headline').checked };
}

let previewTimer, previewRun = 0;
function previewMute() {
  clearTimeout(previewTimer);
  const run = ++previewRun;
  const phrases = $('mute-phrase').value.trim();
  if (!phrases) { $('mute-preview').textContent = ''; return; }
  previewTimer = setTimeout(async () => {
    try {
      const { count } = await api('POST', '/mutes/preview', { phrases, headlineOnly: $('mute-headline').checked });
      if (run === previewRun) $('mute-preview').textContent = count ? `Matches ${plural(count, 'article')} you have now` : 'Matches nothing yet, but will catch new articles';
    } catch { /* the preview is only a nicety */ }
  }, 200);
}

// ---- Dialogs and buttons ----

function openFeed(feed = null) {
  editing = feed;
  $('feed-form').reset();
  $('feed-form').querySelector('.error').textContent = '';
  $('feed-heading').textContent = feed ? 'Edit feed' : 'Add feed';
  $('feed-submit').textContent = feed ? 'Save' : 'Add';
  $('feed-url-row').hidden = !!feed;
  $('feed-title-row').hidden = !feed;
  $('feed-title').value = feed?.title ?? '';
  $('feed-folder').value = feed?.folder ?? '';
  closeMenu();
  $('feed-dialog').showModal();
}

function onSubmit(form, button, work) {
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const error = form.querySelector('.error');
    error.textContent = '';
    button.disabled = true;
    try { await work(); form.closest('dialog').close(); }
    catch (err) { error.textContent = err.message; }
    finally { button.disabled = false; }
  });
}

onSubmit($('mute-form'), $('mute-submit'), async () => {
  const input = muteInput();
  await (editing ? api('PUT', '/mutes/' + editing.id, input) : api('POST', '/mutes', input));
  await reload();
});

onSubmit($('feed-form'), $('feed-submit'), async () => {
  const folder = $('feed-folder').value;
  if (editing) await api('PATCH', '/feeds/' + editing.id, { title: $('feed-title').value, folder });
  else {
    const added = await api('POST', '/feeds', { url: $('feed-url').value, folder });
    view = { type: 'feed', id: added.id };
    setFolder(folder.trim(), true);
  }
  await reload();
});

function closeMenu() {
  document.body.classList.remove('menu-open');
  $('scrim').hidden = true;
  $('menu').setAttribute('aria-expanded', 'false');
}
$('menu').onclick = () => { document.body.classList.add('menu-open'); $('scrim').hidden = false; $('menu').setAttribute('aria-expanded', 'true'); };
$('scrim').onclick = closeMenu;
document.addEventListener('keydown', e => { if (e.key === 'Escape') closeMenu(); });

$('durations').append(...DURATIONS.map(([value, label]) =>
  h('label', {}, h('input', { type: 'radio', name: 'duration', value }), h('span', {}, label))));
$('durations').addEventListener('change', () => {
  $('until-row').hidden = duration() !== 'date';
  if (duration() === 'date') $('mute-until').focus();
});
$('mute-phrase').oninput = $('mute-headline').onchange = previewMute;
document.querySelectorAll('[data-close]').forEach(b => { b.onclick = () => b.closest('dialog').close(); });

$('mute').onclick = () => openMute();
$('add-feed').onclick = () => openFeed();
$('import').onclick = () => $('opml-file').click();
$('hidden-note').onclick = () => go({ type: 'mutes' });
$('more').onclick = e => busy(e.target, 'Loading…', () => loadArticles(true));
$('refresh').onclick = e => busy(e.target, 'Refreshing…', async () => { await api('POST', '/refresh'); await reload(); });
$('mark-read').onclick = e => busy(e.target, null, async () => {
  const { marked } = await api('POST', '/articles/read', query());
  await reload();
  toast(marked ? `Marked ${plural(marked, 'article')} read` : 'Nothing unread here');
});
$('unread').checked = localStorage.getItem('unread') !== '0';
$('undo').onclick = undoRead;
$('unread').onchange = () => { localStorage.setItem('unread', $('unread').checked ? '1' : '0'); reload(); };

let searchTimer;
$('search').oninput = () => { clearTimeout(searchTimer); searchTimer = setTimeout(reload, 250); };

$('opml-file').onchange = async () => {
  const file = $('opml-file').files[0];
  $('opml-file').value = '';
  if (!file) return;
  toast('Importing your feeds…');
  try {
    const { added, skipped } = await api('POST', '/opml', { xml: await file.text() });
    go({ type: 'all' });
    toast(`Added ${plural(added, 'feed')}` + (skipped ? `, ${skipped} already here` : ''));
  } catch (e) { toast(e.message); }
};

// Pick up new articles and finished mutes, but never move the list while someone is reading it.
setInterval(() => {
  if (document.querySelector('dialog[open]')) return;
  if (scrollY < 100 && view.type !== 'mutes') reload(); else loadState().catch(() => {});
}, 60_000);

reload();

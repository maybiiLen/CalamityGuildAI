const state = {
  world: null,
  ageSeconds: -1,
  album: [],
  trashCount: 0,
  filter: 'all',
  cleanMode: false,
  selectedForTrash: new Set(),
  lightboxIndex: -1,
  staticMode: false,
  radarPoints: [],
};

const $ = (sel) => document.querySelector(sel);
const $$ = (sel) => Array.from(document.querySelectorAll(sel));

function showToast(msg) {
  const el = $('#toast');
  el.textContent = msg;
  el.classList.remove('hidden');
  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => el.classList.add('hidden'), 2800);
}

function formatTime(iso) {
  try {
    const d = new Date(iso);
    return d.toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
  } catch {
    return iso || '';
  }
}

function eventTagHtml(ev) {
  if (ev === 'BuildComplete') return '<span class="tag tag-build">🏰 BUILD</span>';
  if (ev === 'BossVictory') return '<span class="tag tag-boss">💀 BOSS KILL</span>';
  return '<span class="tag tag-candid">📷 CANDID</span>';
}

async function fetchJson(liveUrl, staticUrl) {
  try {
    const r = await fetch(liveUrl, { cache: 'no-store' });
    if (r.ok) return await r.json();
  } catch {}
  state.staticMode = true;
  const r2 = await fetch(staticUrl, { cache: 'no-store' });
  return await r2.json();
}

async function syncAll(silent = false) {
  try {
    const [stRes, albRes] = await Promise.all([
      fetchJson('/api/state', './static_data/state.json'),
      fetchJson('/api/album', './static_data/album.json'),
    ]);

    state.world = stRes.state || stRes;
    state.ageSeconds = typeof stRes.ageSeconds === 'number' ? stRes.ageSeconds : -1;
    state.album = albRes.items || [];
    state.trashCount = albRes.trashCount || 0;

    renderTopbar();
    renderAlbum();
    renderRadar();
    renderRoster();
    if (!silent) showToast('Synced live guild state & album');
  } catch (err) {
    console.error(err);
    $('#liveStatus').textContent = 'OFFLINE';
  }
}

function renderTopbar() {
  const w = state.world || {};
  const perf = w.perf || {};
  const ms = w.magicStorage || {};
  const housing = (w.worldIntel && w.worldIntel.housing) || {};

  if (state.staticMode) {
    $('#liveStatus').textContent = 'STATIC SNAPSHOT';
  } else if (state.ageSeconds >= 0 && state.ageSeconds < 60) {
    $('#liveStatus').textContent = `LIVE · v${w.modVersion || '?'}`;
  } else {
    $('#liveStatus').textContent = `PAUSED · v${w.modVersion || '?'}`;
  }

  $('#stageVal').textContent = w.stage || '—';
  $('#tpsVal').textContent = perf.tpsEst ? `${perf.tpsEst}` : '—';
  $('#navMsVal').textContent = typeof perf.navMs === 'number' ? `${perf.navMs.toFixed(2)}ms` : '—';
  $('#goldVal').textContent = typeof ms.unfavoritedGold === 'number' ? `${ms.unfavoritedGold.toFixed(1)}g` : '—';
  const pylons = housing.pylonsActive || [];
  $('#pylonVal').textContent = `${pylons.length}/8`;
  $('#albumCountBadge').textContent = state.album.length;

  const restoreBtn = $('#btnRestoreTrash');
  $('#trashCount').textContent = state.trashCount;
  restoreBtn.classList.toggle('hidden', state.trashCount <= 0 || state.staticMode);
}

function getFilteredAlbum() {
  return state.album.filter((item) => {
    if (state.filter === 'all') return true;
    if (state.filter === 'favorite') return item.favorite;
    return item.eventType === state.filter;
  });
}

function renderAlbum() {
  const items = getFilteredAlbum();
  const heroEl = $('#heroShotContainer');
  const gridEl = $('#albumGrid');
  const emptyEl = $('#albumEmpty');

  $('#selectedCount').textContent = state.selectedForTrash.size;
  $('#btnBulkDelete').classList.toggle('hidden', !state.cleanMode || state.selectedForTrash.size === 0);

  if (items.length === 0) {
    heroEl.classList.add('hidden');
    gridEl.innerHTML = '';
    emptyEl.classList.remove('hidden');
    return;
  }
  emptyEl.classList.add('hidden');

  // Feature best shot (BuildComplete or Favorite or newest) in Hero banner when not in Clean Mode
  const featured = items.find((i) => i.favorite) || items.find((i) => i.eventType === 'BuildComplete') || items[0];
  if (!state.cleanMode && featured) {
    heroEl.classList.remove('hidden');
    heroEl.innerHTML = `
      <img src="${featured.url}" alt="${escapeHtml(featured.caption)}" />
      <div class="hero-overlay">
        <div>${eventTagHtml(featured.eventType)} ${featured.favorite ? '<span class="tag tag-fav">★ FEATURED</span>' : ''}</div>
        <div class="hero-title">${escapeHtml(featured.caption)}</div>
        <div class="hero-meta">Shot by ${escapeHtml(featured.photographer)} · (${featured.tileX}, ${featured.tileY}) · ${formatTime(featured.timestampUtc)} · ${featured.sizeKb} KB</div>
      </div>
    `;
    heroEl.onclick = () => openLightboxByFile(featured.fileName);
  } else {
    heroEl.classList.add('hidden');
  }

  gridEl.innerHTML = items.map((item) => {
    const sel = state.selectedForTrash.has(item.fileName);
    return `
      <article class="photo-card ${sel ? 'selected-trash' : ''}" data-fn="${escapeAttr(item.fileName)}">
        <div class="photo-media" data-open="${escapeAttr(item.fileName)}">
          <img class="photo-thumb" src="${item.url}" loading="lazy" alt="${escapeHtml(item.caption)}" />
          <div class="photo-top-badges">
            ${eventTagHtml(item.eventType)}
            ${!state.cleanMode && item.favorite ? '<span class="tag tag-fav">★</span>' : ''}
          </div>
          ${state.cleanMode ? `<div class="check-overlay">${sel ? '✓' : ''}</div>` : ''}
        </div>
        <div class="photo-body">
          <div class="photo-caption">${escapeHtml(item.caption)}</div>
          <div class="photo-footer">
            <span>📸 ${escapeHtml(item.photographer)} · ${formatTime(item.timestampUtc)}</span>
            ${state.staticMode ? '' : `
              <div class="photo-actions">
                <button class="btn-icon" data-fav="${escapeAttr(item.fileName)}" title="Toggle Favorite">${item.favorite ? '★' : '☆'}</button>
                <button class="btn-icon" data-rename="${escapeAttr(item.fileName)}" title="Rename Caption">✏️</button>
                <button class="btn-icon" data-del="${escapeAttr(item.fileName)}" title="Move to Trash">🗑️</button>
              </div>
            `}
          </div>
        </div>
      </article>
    `;
  }).join('');

  gridEl.querySelectorAll('[data-open]').forEach((el) => {
    el.onclick = () => {
      const fn = el.getAttribute('data-open');
      if (state.cleanMode) {
        if (state.selectedForTrash.has(fn)) state.selectedForTrash.delete(fn);
        else state.selectedForTrash.add(fn);
        renderAlbum();
      } else {
        openLightboxByFile(fn);
      }
    };
  });

  gridEl.querySelectorAll('[data-fav]').forEach((btn) => {
    btn.onclick = (e) => { e.stopPropagation(); toggleFavorite(btn.getAttribute('data-fav')); };
  });
  gridEl.querySelectorAll('[data-rename]').forEach((btn) => {
    btn.onclick = (e) => { e.stopPropagation(); promptRename(btn.getAttribute('data-rename')); };
  });
  gridEl.querySelectorAll('[data-del]').forEach((btn) => {
    btn.onclick = (e) => { e.stopPropagation(); trashPhotos([btn.getAttribute('data-del')]); };
  });
}

async function toggleFavorite(fileName) {
  const r = await fetch('/api/album/favorite', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ fileName }),
  });
  if (r.ok) {
    const res = await r.json();
    const item = state.album.find((x) => x.fileName === fileName);
    if (item) item.favorite = res.favorite;
    renderAlbum();
    if (state.lightboxIndex >= 0) renderLightbox();
    showToast(res.favorite ? '★ Added to Favorites' : 'Removed from Favorites');
  }
}

async function promptRename(fileName) {
  const item = state.album.find((x) => x.fileName === fileName);
  const next = window.prompt('New caption for this guild screenshot:', item ? item.caption : '');
  if (!next || !next.trim()) return;
  const r = await fetch('/api/album/caption', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ fileName, caption: next.trim() }),
  });
  if (r.ok) {
    if (item) item.caption = next.trim();
    renderAlbum();
    if (state.lightboxIndex >= 0) renderLightbox();
    showToast('✏️ Caption updated');
  }
}

async function trashPhotos(fileNames) {
  if (!fileNames || fileNames.length === 0) return;
  const r = await fetch('/api/album/delete', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ fileNames }),
  });
  if (r.ok) {
    fileNames.forEach((fn) => state.selectedForTrash.delete(fn));
    closeLightbox();
    await syncAll(true);
    showToast(`🗑️ Moved ${fileNames.length} photo(s) to Album/_trash`);
  }
}

async function restoreTrash() {
  const r = await fetch('/api/album/restore', { method: 'POST' });
  if (r.ok) {
    const res = await r.json();
    await syncAll(true);
    showToast(`↩ Restored ${(res.restored || []).length} photo(s) from trash`);
  }
}

function openLightboxByFile(fileName) {
  const items = getFilteredAlbum();
  const idx = items.findIndex((x) => x.fileName === fileName);
  if (idx < 0) return;
  state.lightboxIndex = idx;
  renderLightbox();
  $('#lightbox').classList.remove('hidden');
}

function renderLightbox() {
  const items = getFilteredAlbum();
  if (state.lightboxIndex < 0 || state.lightboxIndex >= items.length) {
    closeLightbox();
    return;
  }
  const item = items[state.lightboxIndex];
  $('#lbImage').src = item.url;
  $('#lbCaption').textContent = item.caption;
  $('#lbBadges').innerHTML = `${eventTagHtml(item.eventType)} ${item.favorite ? '<span class="tag tag-fav">★ FAVORITE</span>' : ''}`;
  $('#lbSub').textContent = `Photographer: ${item.photographer}  |  World: ${item.worldName}  |  Coords: (${item.tileX}, ${item.tileY})  |  ${formatTime(item.timestampUtc)}  |  ${item.sizeKb} KB`;
  $('#lbDownload').href = item.url;
  $('#lbDownload').setAttribute('download', item.fileName);
  $('#lbFavBtn').textContent = item.favorite ? '★ Favorited' : '☆ Favorite';
  $('#lbFavBtn').classList.toggle('active', item.favorite);
  $('#lbFavBtn').onclick = () => toggleFavorite(item.fileName);
  $('#lbEditCaption').onclick = () => promptRename(item.fileName);
  $('#lbDeleteBtn').onclick = () => trashPhotos([item.fileName]);
  $('#lbFavBtn').classList.toggle('hidden', state.staticMode);
  $('#lbEditCaption').classList.toggle('hidden', state.staticMode);
  $('#lbDeleteBtn').classList.toggle('hidden', state.staticMode);
}

function closeLightbox() {
  state.lightboxIndex = -1;
  $('#lightbox').classList.add('hidden');
}

/* LIVE WORLD RADAR */
function renderRadar() {
  const w = state.world;
  if (!w) return;
  const ws = w.worldSize || { maxTilesX: 8400, maxTilesY: 2400, worldSurface: 620, rockLayer: 813 };
  $('#worldDimLabel').textContent = `${ws.maxTilesX} × ${ws.maxTilesY}`;

  const canvas = $('#worldCanvas');
  const ctx = canvas.getContext('2d');
  const cw = canvas.width;
  const ch = canvas.height;
  const sx = (tx) => (tx / ws.maxTilesX) * cw;
  const sy = (ty) => (ty / ws.maxTilesY) * ch;

  // Sky / Surface / Cavern / Underworld strata
  ctx.clearRect(0, 0, cw, ch);
  const surfY = sy(ws.worldSurface);
  const rockY = sy(ws.rockLayer);
  const hellY = sy(ws.maxTilesY - 200);

  const skyGrad = ctx.createLinearGradient(0, 0, 0, surfY);
  skyGrad.addColorStop(0, '#091124');
  skyGrad.addColorStop(1, '#142544');
  ctx.fillStyle = skyGrad;
  ctx.fillRect(0, 0, cw, surfY);

  ctx.fillStyle = '#181412';
  ctx.fillRect(0, surfY, cw, rockY - surfY);
  ctx.fillStyle = '#111219';
  ctx.fillRect(0, rockY, cw, hellY - rockY);
  ctx.fillStyle = '#240f14';
  ctx.fillRect(0, hellY, cw, ch - hellY);

  // Layer lines
  ctx.strokeStyle = 'rgba(75, 225, 255, 0.22)';
  ctx.lineWidth = 1;
  [surfY, rockY, hellY].forEach((y) => {
    ctx.beginPath();
    ctx.moveTo(0, y);
    ctx.lineTo(cw, y);
    ctx.stroke();
  });

  state.radarPoints = [];

  // Pylons
  const pylons = (w.perf && w.perf.pylonCoords) || [];
  pylons.forEach((p) => {
    const x = sx(p.x), y = sy(p.y);
    ctx.fillStyle = '#3ee6a2';
    ctx.beginPath();
    ctx.moveTo(x, y - 6);
    ctx.lineTo(x + 5, y);
    ctx.lineTo(x, y + 6);
    ctx.lineTo(x - 5, y);
    ctx.closePath();
    ctx.fill();
    state.radarPoints.push({ x, y, r: 9, label: `Active Pylon\n(${p.x}, ${p.y})` });
  });

  // Aether Shimmer
  const aether = w.worldIntel && w.worldIntel.aether;
  if (aether && aether.found && aether.tileX > 0) {
    const x = sx(aether.tileX), y = sy(aether.tileY);
    ctx.fillStyle = '#c58cff';
    ctx.beginPath();
    ctx.arc(x, y, 6, 0, Math.PI * 2);
    ctx.fill();
    state.radarPoints.push({ x, y, r: 10, label: `Aether Shimmer\n${aether.compass || ''}\n(${aether.tileX}, ${aether.tileY})` });
  }

  // Built Towns / Build Sites
  const towns = (w.worldIntel && w.worldIntel.builtTowns) || [];
  towns.forEach((t) => {
    const x = sx(t.tileX), y = sy(t.tileY);
    ctx.strokeStyle = '#f7c95c';
    ctx.lineWidth = 2;
    ctx.strokeRect(x - 5, y - 5, 10, 10);
    state.radarPoints.push({ x, y, r: 10, label: `${t.biome} Town\nCompleted: ${t.completed ? 'Yes' : 'Building'}\n(${t.tileX}, ${t.tileY})` });
  });

  // AI Squad + Nav target vectors
  (w.members || []).forEach((m) => {
    const x = sx(m.tileX || 0), y = sy(m.tileY || 0);
    const nav = m.nav || {};
    if (nav.targetX > 0 && nav.targetY > 0) {
      ctx.strokeStyle = 'rgba(75, 225, 255, 0.25)';
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      ctx.moveTo(x, y);
      ctx.lineTo(sx(nav.targetX), sy(nav.targetY));
      ctx.stroke();
      ctx.setLineDash([]);
    }
    ctx.fillStyle = '#4be1ff';
    ctx.beginPath();
    ctx.arc(x, y, 4.5, 0, Math.PI * 2);
    ctx.fill();
    ctx.fillStyle = 'rgba(237, 242, 255, 0.9)';
    ctx.font = '10px JetBrains Mono';
    ctx.fillText(m.name || '?', x + 6, y - 4);
    state.radarPoints.push({
      x, y, r: 10,
      label: `${m.name} (${m.guildClass})\nPos: (${m.tileX}, ${m.tileY})\nNav: ${nav.status || 'Idle'} · ${nav.action || ''}\nPylon Hops: ${nav.pylonHops || 0}`
    });
  });

  // Kirito
  if (w.kirito) {
    const x = sx(w.kirito.tileX), y = sy(w.kirito.tileY);
    ctx.fillStyle = '#ff3e66';
    ctx.beginPath();
    ctx.arc(x, y, 6, 0, Math.PI * 2);
    ctx.fill();
    ctx.strokeStyle = '#fff';
    ctx.lineWidth = 1.5;
    ctx.stroke();
    state.radarPoints.push({ x, y, r: 11, label: `Kirito (Leader)\nHP: ${w.kirito.hp}/${w.kirito.maxHp}\n(${w.kirito.tileX}, ${w.kirito.tileY})` });
  }

  // Projects list
  const projs = (w.worldIntel && w.worldIntel.activeProjects) || [];
  $('#projectCountLabel').textContent = `${projs.length} active`;
  $('#projectsList').innerHTML = projs.length === 0
    ? '<p class="subtext">No active Life-Skill projects right now.</p>'
    : projs.map((p) => `
        <div class="project-item">
          <div class="project-top">
            <span>${escapeHtml(p.summary || p.id)}</span>
            <span class="mono-sub">${p.progressPercent || 0}%</span>
          </div>
          <div class="progress-track"><div class="progress-fill" style="width:${Math.min(100, Math.max(4, p.progressPercent || 0))}%"></div></div>
        </div>
      `).join('');

  // World Intel
  const housing = (w.worldIntel && w.worldIntel.housing) || {};
  $('#npcCountLabel').textContent = `${housing.totalTownNpcs || 0} Town NPCs`;
  $('#worldIntelBox').innerHTML = `
    <div class="intel-row"><span class="intel-key">Active Pylons</span><span class="intel-val">${(housing.pylonsActive || []).join(', ') || 'None'}</span></div>
    <div class="intel-row"><span class="intel-key">Missing Pylons</span><span class="intel-val">${(housing.pylonsMissing || []).join(', ') || 'None'}</span></div>
    <div class="intel-row"><span class="intel-key">Aether Shimmer</span><span class="intel-val">${aether ? (aether.compass || `${aether.tileX}, ${aether.tileY}`) : 'Unknown'}</span></div>
    <div class="intel-row"><span class="intel-key">Magic Storage</span><span class="intel-val">${w.magicStorage ? `${w.magicStorage.usedSlots}/${w.magicStorage.totalCapacity} (${w.magicStorage.fillPercent}%)` : '—'}</span></div>
    <div class="intel-row"><span class="intel-key">Nav Breakdown</span><span class="intel-val">${w.perf ? `Exec ${w.perf.execMs}ms · Macro ${w.perf.macroMs}ms · Micro ${w.perf.microMs}ms` : '—'}</span></div>
  `;
}

function renderRoster() {
  const w = state.world;
  if (!w) return;
  const ms = w.magicStorage || {};
  $('#storageSummary').textContent = ms.connected
    ? `Magic Storage: ${ms.usedSlots}/${ms.totalCapacity} slots · ${ms.unfavoritedGold}g unfavorited`
    : '';

  const cards = [];
  if (w.kirito) {
    const k = w.kirito;
    const pct = Math.max(0, Math.min(100, (k.hp / Math.max(1, k.maxHp)) * 100));
    cards.push(`
      <article class="member-card is-kirito">
        <div class="member-head">
          <span class="member-name">👑 ${escapeHtml(k.name)}</span>
          <span class="class-badge class-Melee">LEADER · MELEE</span>
        </div>
        <div class="hp-bar"><div class="hp-fill" style="width:${pct}%"></div></div>
        <div class="member-stats">
          <div>HP: <strong>${k.hp}/${k.maxHp}</strong></div>
          <div>Pos: <strong>(${k.tileX}, ${k.tileY})</strong></div>
          <div>Weapon: <strong>${escapeHtml(k.heldItem || '—')}</strong></div>
          <div>Armor: <strong>${escapeHtml(k.helmet || '—')}</strong></div>
        </div>
      </article>
    `);
  }

  (w.members || []).forEach((m) => {
    const pct = Math.max(0, Math.min(100, (m.hp / Math.max(1, m.maxHp)) * 100));
    const nav = m.nav || {};
    cards.push(`
      <article class="member-card">
        <div class="member-head">
          <span class="member-name">${escapeHtml(m.name)}</span>
          <span class="class-badge class-${escapeAttr(m.guildClass || '')}">${escapeHtml(m.guildClass || '?')}</span>
        </div>
        <div class="hp-bar"><div class="hp-fill" style="width:${pct}%"></div></div>
        <div class="member-stats">
          <div>HP: <strong>${m.hp}/${m.maxHp}</strong></div>
          <div>Goal: <strong>${escapeHtml(m.goalName || m.goalId || '—')}</strong></div>
          <div>Weapon: <strong>${escapeHtml(m.weapon || '—')}</strong></div>
          <div>Hook: <strong>${escapeHtml(m.hook || 'None')}</strong></div>
          <div>Pylon Hops: <strong>${nav.pylonHops || 0}</strong></div>
          <div>Tiles Built: <strong>${m.tilesBuilt || 0}</strong></div>
        </div>
        <div class="nav-chip">
          ${escapeHtml(nav.status || 'Idle')} · ${escapeHtml(nav.action || '—')} · T${nav.stuckTier || 0} · (${m.tileX}, ${m.tileY})
        </div>
      </article>
    `);
  });

  $('#rosterGrid').innerHTML = cards.join('');
}

function escapeHtml(s) {
  return String(s || '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function escapeAttr(s) { return escapeHtml(s); }

/* UI EVENT BINDINGS */
$$('.tab').forEach((btn) => {
  btn.onclick = () => {
    $$('.tab').forEach((b) => b.classList.remove('active'));
    $$('.tab-panel').forEach((p) => p.classList.remove('active'));
    btn.classList.add('active');
    $(`#tab-${btn.dataset.tab}`).classList.add('active');
    if (btn.dataset.tab === 'radar') renderRadar();
  };
});

$$('#albumFilters .filter-pill').forEach((btn) => {
  btn.onclick = () => {
    $$('#albumFilters .filter-pill').forEach((b) => b.classList.remove('active'));
    btn.classList.add('active');
    state.filter = btn.dataset.filter;
    renderAlbum();
  };
});

$('#chkPixelMode').onchange = (e) => document.body.classList.toggle('pixel-mode', e.target.checked);

$('#btnCleanMode').onclick = () => {
  state.cleanMode = !state.cleanMode;
  state.selectedForTrash.clear();
  $('#btnCleanMode').classList.toggle('active', state.cleanMode);
  $('#btnCleanMode').textContent = state.cleanMode ? '✓ Done Cleaning' : '🧹 Clean Mode';
  renderAlbum();
};

$('#btnBulkDelete').onclick = () => trashPhotos(Array.from(state.selectedForTrash));
$('#btnRestoreTrash').onclick = restoreTrash;
$('#btnRefreshNow').onclick = () => syncAll(false);

$('#btnExportStatic').onclick = async () => {
  const r = await fetch('/api/export-static', { method: 'POST' });
  if (r.ok) {
    const res = await r.json();
    showToast(`⬇ Exported static site (${res.photos} photos) to dist/`);
  }
};

$('#lbClose').onclick = closeLightbox;
$('#lightboxBackdrop').onclick = closeLightbox;
$('#lbPrev').onclick = () => {
  const n = getFilteredAlbum().length;
  if (n > 0) { state.lightboxIndex = (state.lightboxIndex - 1 + n) % n; renderLightbox(); }
};
$('#lbNext').onclick = () => {
  const n = getFilteredAlbum().length;
  if (n > 0) { state.lightboxIndex = (state.lightboxIndex + 1) % n; renderLightbox(); }
};

window.addEventListener('keydown', (e) => {
  if (state.lightboxIndex < 0) return;
  if (e.key === 'Escape') closeLightbox();
  if (e.key === 'ArrowLeft') $('#lbPrev').click();
  if (e.key === 'ArrowRight') $('#lbNext').click();
  if (e.key.toLowerCase() === 'f') $('#lbFavBtn').click();
});

// Interactive hover tooltip on world radar
$('#worldCanvas').addEventListener('mousemove', (e) => {
  const canvas = $('#worldCanvas');
  const rect = canvas.getBoundingClientRect();
  const mx = (e.clientX - rect.left) * (canvas.width / rect.width);
  const my = (e.clientY - rect.top) * (canvas.height / rect.height);
  const hit = state.radarPoints.find((pt) => Math.hypot(pt.x - mx, pt.y - my) <= pt.r + 3);
  const tip = $('#radarTooltip');
  if (hit) {
    tip.textContent = hit.label;
    tip.style.left = `${Math.min(rect.width - 210, Math.max(10, e.clientX - rect.left + 12))}px`;
    tip.style.top = `${Math.max(10, e.clientY - rect.top - 12)}px`;
    tip.classList.remove('hidden');
  } else {
    tip.classList.add('hidden');
  }
});
$('#worldCanvas').addEventListener('mouseleave', () => $('#radarTooltip').classList.add('hidden'));

syncAll(true);
setInterval(() => syncAll(true), 6000);

(() => {
  'use strict';

  const state = {
    catalog: [],
    favorites: new Set(),
    history: [],
    historyIndex: -1,
    current: null,
    category: 'all',
    muted: true,
    paused: false,
    coverMode: true,
    switching: false,
    consecutiveFailures: 0,
    requestSeq: 0,
    ytReady: false,
    pendingVideoId: null,
    player: null,
    hideTimer: null,
    loadWatchdog: null,
    clockTimer: null,
    toastTimer: null,
  };

  const el = {
    body: document.body,
    tuningOverlay: document.getElementById('tuning-overlay'),
    tuningKicker: document.getElementById('tuning-kicker'),
    tuningTitle: document.getElementById('tuning-title'),
    tuningSubtitle: document.getElementById('tuning-subtitle'),
    locationName: document.getElementById('location-name'),
    locationCountry: document.getElementById('location-country'),
    locationTime: document.getElementById('location-time'),
    locationChannel: document.getElementById('location-channel'),
    sourceDot: document.getElementById('source-dot'),
    interactionLayer: document.getElementById('interaction-layer'),
    btnPrev: document.getElementById('btn-prev'),
    btnNext: document.getElementById('btn-next'),
    btnPlay: document.getElementById('btn-play'),
    iconPause: document.getElementById('icon-pause'),
    iconPlay: document.getElementById('icon-play'),
    btnMute: document.getElementById('btn-mute'),
    iconMuted: document.getElementById('icon-muted'),
    iconUnmuted: document.getElementById('icon-unmuted'),
    btnFav: document.getElementById('btn-fav'),
    btnFit: document.getElementById('btn-fit'),
    btnDrawer: document.getElementById('btn-drawer'),
    btnCloseDrawer: document.getElementById('btn-close-drawer'),
    btnDiscover: document.getElementById('btn-discover'),
    btnExternal: document.getElementById('btn-external'),
    btnFullscreen: document.getElementById('btn-fullscreen'),
    drawer: document.getElementById('drawer'),
    drawerCount: document.getElementById('drawer-count'),
    drawerList: document.getElementById('drawer-list'),
    toast: document.getElementById('toast'),
    catChips: Array.from(document.querySelectorAll('.cat-chip')),
  };

  const categoryLabels = {
    all: 'Todo',
    naturaleza: 'Naturaleza',
    playa: 'Playa',
    montana: 'Montaña',
    ciudad: 'Ciudad',
    favoritos: 'Favoritos',
  };

  function postNative(payload) {
    try {
      window.chrome?.webview?.postMessage(payload);
    } catch { /* running outside WebView2 */ }
  }

  function showToast(msg, duration = 2400) {
    el.toast.textContent = msg;
    el.toast.classList.add('visible');
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(() => el.toast.classList.remove('visible'), duration);
  }

  function wakeHud() {
    el.body.classList.add('ui-visible');
    clearTimeout(state.hideTimer);
    state.hideTimer = setTimeout(() => {
      if (!el.body.classList.contains('drawer-open') && !state.switching) {
        el.body.classList.remove('ui-visible');
      }
    }, 3400);
  }

  function showTuning(title, subtitle, kicker = 'SINTONIZANDO EN VIVO') {
    el.tuningKicker.textContent = kicker;
    el.tuningTitle.textContent = title;
    el.tuningSubtitle.textContent = subtitle;
    el.tuningOverlay.classList.add('active');
  }

  function hideTuning() {
    el.tuningOverlay.classList.remove('active');
  }

  function clearWatchdog() {
    clearTimeout(state.loadWatchdog);
    state.loadWatchdog = null;
  }

  function armWatchdog() {
    clearWatchdog();
    state.loadWatchdog = setTimeout(() => {
      if (state.switching) {
        handleStreamFailure('timeout');
      }
    }, 11000);
  }

  function loadYouTubeApi() {
    window.onYouTubeIframeAPIReady = () => {
      state.ytReady = true;
      if (state.pendingVideoId) {
        const vid = state.pendingVideoId;
        state.pendingVideoId = null;
        ensureAndPlay(vid);
      }
    };
    const tag = document.createElement('script');
    tag.src = 'https://www.youtube.com/iframe_api';
    tag.async = true;
    tag.onerror = () => {
      showTuning('Sin conexión con YouTube', 'Revisa tu conexión a internet e inténtalo de nuevo.', 'CONEXIÓN');
    };
    document.head.appendChild(tag);
  }

  function ensureAndPlay(videoId) {
    if (!state.ytReady) {
      state.pendingVideoId = videoId;
      return;
    }

    if (!state.player) {
      state.player = new YT.Player('yt-player', {
        videoId,
        playerVars: {
          autoplay: 1,
          mute: state.muted ? 1 : 0,
          controls: 0,
          rel: 0,
          playsinline: 1,
          modestbranding: 1,
          iv_load_policy: 3,
          disablekb: 1,
          fs: 0,
          origin: window.location.origin,
        },
        events: {
          onReady: (ev) => {
            try {
              if (state.muted) ev.target.mute();
              else ev.target.unMute();
              ev.target.playVideo();
            } catch {}
          },
          onStateChange: (ev) => {
            // 1 = PLAYING
            if (ev.data === 1) {
              clearWatchdog();
              state.switching = false;
              state.consecutiveFailures = 0;
              state.paused = false;
              syncControlIcons();
              el.btnNext.classList.remove('loading');
              hideTuning();
              wakeHud();
            } else if (ev.data === 2) {
              state.paused = true;
              syncControlIcons();
            } else if (ev.data === 0) {
              // Ended live stream -> skip to next
              handleStreamFailure('ended');
            }
          },
          onError: (ev) => {
            handleStreamFailure(`yt-${ev.data}`);
          },
        },
      });
    } else {
      try {
        state.player.loadVideoById({ videoId });
        if (state.muted) state.player.mute();
        else state.player.unMute();
        state.player.playVideo();
      } catch {
        handleStreamFailure('player-load-exception');
      }
    }
  }

  async function handleStreamFailure(reason) {
    clearWatchdog();
    if (!state.current) return;

    const failed = state.current;
    state.consecutiveFailures += 1;

    // Report dead stream to backend so we don't pick it again this session
    fetch('/api/report-dead', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ id: failed.id, videoId: failed.videoId, reason }),
    }).catch(() => {});

    // Try backup videoId first if present and different
    if (failed.backupVideoId && failed.backupVideoId !== failed.videoId && !failed._triedBackup) {
      failed._triedBackup = true;
      failed.videoId = failed.backupVideoId;
      showTuning(failed.name, 'Cambiando a cámara alternativa...', 'SEÑAL ALTERNATIVA');
      armWatchdog();
      ensureAndPlay(failed.videoId);
      return;
    }

    if (state.consecutiveFailures >= 6) {
      state.switching = false;
      el.btnNext.classList.remove('loading');
      showTuning(
        'No se pudo sintonizar el video',
        'Comprueba tu conexión a internet o pulsa "Cambiar paisaje".',
        'REINTENTAR'
      );
      return;
    }

    showToast('Esa cámara no respondió, buscando otra en vivo...');
    await goNext(true);
  }

  function updateLocationHud(item) {
    el.locationName.textContent = item.name;
    el.locationCountry.textContent = item.country || categoryLabels[item.category] || 'En vivo';
    if (item.channelName) {
      el.locationChannel.textContent = item.channelName;
      el.locationChannel.classList.remove('hidden');
      el.sourceDot.classList.remove('hidden');
    } else {
      el.locationChannel.textContent = '';
      el.locationChannel.classList.add('hidden');
      el.sourceDot.classList.add('hidden');
    }
    updateLocalClock();
    postNative({ action: 'setTitle', title: `WindowsPlay — ${item.name} (En vivo)` });
    syncFavIcon();
    renderDrawer();
  }

  function updateLocalClock() {
    if (!state.current) {
      el.locationTime.textContent = '--:--';
      return;
    }
    try {
      const fmt = new Intl.DateTimeFormat('es-ES', {
        hour: '2-digit',
        minute: '2-digit',
        timeZone: state.current.timeZone || 'UTC',
      });
      el.locationTime.textContent = `${fmt.format(new Date())} local`;
    } catch {
      el.locationTime.textContent = 'En vivo';
    }
  }

  function syncFavIcon() {
    const isFav = state.current && state.favorites.has(state.current.id);
    el.btnFav.classList.toggle('fav-active', Boolean(isFav));
  }

  function syncControlIcons() {
    el.iconMuted.classList.toggle('hidden', !state.muted);
    el.iconUnmuted.classList.toggle('hidden', state.muted);
    el.iconPause.classList.toggle('hidden', state.paused);
    el.iconPlay.classList.toggle('hidden', !state.paused);
    el.btnPrev.disabled = state.historyIndex <= 0;
    el.btnFit.classList.toggle('active-mode', !state.coverMode);
  }

  function playItem(item, pushHistory = true) {
    state.current = item;
    state.switching = true;
    state.paused = false;
    el.btnNext.classList.add('loading');

    if (pushHistory) {
      if (state.historyIndex < state.history.length - 1) {
        state.history = state.history.slice(0, state.historyIndex + 1);
      }
      state.history.push(item);
      if (state.history.length > 40) state.history.shift();
      state.historyIndex = state.history.length - 1;
    }

    updateLocationHud(item);
    syncControlIcons();
    showTuning(item.name, item.country ? `${item.country} • Señal en directo` : 'Conectando con la cámara en directo...');
    armWatchdog();
    ensureAndPlay(item.videoId);
    wakeHud();
  }

  async function goNext(isRetry = false) {
    if (!isRetry) {
      state.consecutiveFailures = 0;
    }
    state.switching = true;
    el.btnNext.classList.add('loading');
    showTuning(
      isRetry ? 'Buscando otra cámara...' : 'Cambiando paisaje...',
      `Categoría: ${categoryLabels[state.category] || 'Todo'}`
    );

    const reqId = ++state.requestSeq;
    const recentIds = state.history.slice(-8).map((x) => x.id);
    if (state.current && !recentIds.includes(state.current.id)) {
      recentIds.push(state.current.id);
    }

    try {
      const qs = new URLSearchParams({
        category: state.category,
        exclude: recentIds.join(','),
        verify: '1',
      });
      const res = await fetch(`/api/next?${qs.toString()}`);
      const data = await res.json();
      if (reqId !== state.requestSeq) return;

      if (!data.item) {
        state.switching = false;
        el.btnNext.classList.remove('loading');
        if (state.category === 'favoritos') {
          showToast('Todavía no tienes favoritos guardados');
          hideTuning();
        } else {
          showTuning('Sin paisajes disponibles', data.error || 'Prueba otra categoría o descubre más cámaras.', 'SIN SEÑAL');
        }
        return;
      }

      if (!state.catalog.some((x) => x.id === data.item.id)) {
        state.catalog.push(data.item);
      }
      playItem(data.item, true);
    } catch {
      if (reqId !== state.requestSeq) return;
      state.switching = false;
      el.btnNext.classList.remove('loading');
      showTuning('Error de red', 'No se pudo consultar el servidor local.', 'ERROR');
    }
  }

  function goPrev() {
    if (state.historyIndex <= 0) return;
    state.historyIndex -= 1;
    const prev = state.history[state.historyIndex];
    playItem(prev, false);
  }

  function toggleMute() {
    state.muted = !state.muted;
    try {
      if (state.player) {
        if (state.muted) state.player.mute();
        else {
          state.player.unMute();
          state.player.setVolume(80);
        }
      }
    } catch {}
    syncControlIcons();
    showToast(state.muted ? 'Sonido silenciado' : 'Sonido activado', 1400);
    wakeHud();
  }

  function togglePlayPause() {
    if (!state.player) return;
    try {
      if (state.paused) {
        state.player.playVideo();
        state.paused = false;
      } else {
        state.player.pauseVideo();
        state.paused = true;
      }
    } catch {}
    syncControlIcons();
    wakeHud();
  }

  async function toggleFavorite() {
    if (!state.current) return;
    try {
      const res = await fetch('/api/favorite', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ id: state.current.id, item: state.current }),
      });
      const data = await res.json();
      state.favorites = new Set(data.favorites || []);
      syncFavIcon();
      renderDrawer();
      showToast(data.isFavorite ? 'Guardado en favoritos' : 'Quitado de favoritos', 1600);
    } catch {
      showToast('No se pudo actualizar favoritos');
    }
  }

  function toggleFitMode() {
    state.coverMode = !state.coverMode;
    el.body.classList.toggle('mode-cover', state.coverMode);
    el.body.classList.toggle('mode-contain', !state.coverMode);
    syncControlIcons();
    showToast(state.coverMode ? 'Encuadre: Llenar pantalla' : 'Encuadre: Vista completa', 1500);
  }

  function toggleDrawer(force) {
    const open = typeof force === 'boolean' ? force : !el.body.classList.contains('drawer-open');
    el.body.classList.toggle('drawer-open', open);
    el.drawer.setAttribute('aria-hidden', String(!open));
    if (open) {
      el.body.classList.add('ui-visible');
      renderDrawer();
    } else {
      wakeHud();
    }
  }

  function renderDrawer() {
    const filtered = state.catalog.filter((item) => {
      if (state.category === 'all') return true;
      if (state.category === 'favoritos') return state.favorites.has(item.id);
      return item.category === state.category;
    });

    el.drawerCount.textContent = `${filtered.length} ${filtered.length === 1 ? 'paisaje' : 'paisajes'} en "${categoryLabels[state.category] || 'Todo'}"`;
    el.drawerList.innerHTML = '';

    if (filtered.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'drawer-empty';
      empty.textContent =
        state.category === 'favoritos'
          ? 'Aún no tienes paisajes favoritos. Pulsa el corazón mientras ves uno que te guste.'
          : 'No hay paisajes en esta categoría todavía. Pulsa "Descubrir más paisajes en vivo".';
      el.drawerList.appendChild(empty);
      return;
    }

    for (const item of filtered) {
      const btn = document.createElement('button');
      btn.className = 'drawer-item' + (state.current?.id === item.id ? ' active' : '');
      const isFav = state.favorites.has(item.id);

      const info = document.createElement('div');
      info.className = 'drawer-item-info';

      const title = document.createElement('div');
      title.className = 'drawer-item-title';
      title.textContent = item.name;

      const sub = document.createElement('div');
      sub.className = 'drawer-item-sub';
      sub.textContent = item.country || item.channelName || categoryLabels[item.category] || 'En vivo';

      info.appendChild(title);
      info.appendChild(sub);

      const badge = document.createElement('span');
      badge.className = 'drawer-badge' + (isFav ? ' fav' : '');
      badge.textContent = isFav ? '♥ Fav' : (categoryLabels[item.category] || 'Live');

      btn.appendChild(info);
      btn.appendChild(badge);
      btn.addEventListener('click', () => {
        playItem(item, true);
        toggleDrawer(false);
      });
      el.drawerList.appendChild(btn);
    }
  }

  async function discoverMore() {
    el.btnDiscover.disabled = true;
    const orig = el.btnDiscover.querySelector('span').textContent;
    el.btnDiscover.querySelector('span').textContent = 'Buscando cámaras en vivo...';
    try {
      const qs = new URLSearchParams({ category: state.category === 'favoritos' ? 'all' : state.category, count: '4' });
      const res = await fetch(`/api/discover?${qs.toString()}`);
      const data = await res.json();
      await loadCatalog();
      const added = (data.added || []).length;
      showToast(added > 0 ? `Se descubrieron ${added} nuevos paisajes en vivo` : 'No aparecieron nuevas cámaras en este intento');
    } catch {
      showToast('Error al buscar nuevas cámaras');
    } finally {
      el.btnDiscover.disabled = false;
      el.btnDiscover.querySelector('span').textContent = orig;
    }
  }

  async function loadCatalog() {
    const res = await fetch('/api/catalog');
    const data = await res.json();
    state.catalog = data.items || [];
    state.favorites = new Set(data.favorites || []);
    syncFavIcon();
    renderDrawer();
  }

  function bindEvents() {
    ['mousemove', 'mousedown', 'touchstart'].forEach((evt) => {
      window.addEventListener(evt, wakeHud, { passive: true });
    });

    el.interactionLayer.addEventListener('dblclick', () => {
      postNative({ action: 'toggleFullscreen' });
    });

    el.btnNext.addEventListener('click', () => goNext(false));
    el.btnPrev.addEventListener('click', goPrev);
    el.btnMute.addEventListener('click', toggleMute);
    el.btnPlay.addEventListener('click', togglePlayPause);
    el.btnFav.addEventListener('click', toggleFavorite);
    el.btnFit.addEventListener('click', toggleFitMode);
    el.btnDrawer.addEventListener('click', () => toggleDrawer());
    el.btnCloseDrawer.addEventListener('click', () => toggleDrawer(false));
    el.btnDiscover.addEventListener('click', discoverMore);
    el.btnFullscreen.addEventListener('click', () => postNative({ action: 'toggleFullscreen' }));
    el.btnExternal.addEventListener('click', () => {
      if (state.current?.videoId) {
        postNative({ action: 'openExternal', url: `https://www.youtube.com/watch?v=${state.current.videoId}` });
      }
    });

    for (const chip of el.catChips) {
      chip.addEventListener('click', async () => {
        const nextCat = chip.dataset.category || 'all';
        if (nextCat === 'favoritos' && state.favorites.size === 0) {
          showToast('Guarda primero algún paisaje con ♥');
          return;
        }
        state.category = nextCat;
        el.catChips.forEach((c) => c.classList.toggle('active', c === chip));
        renderDrawer();
        await goNext(false);
      });
    }

    window.addEventListener('keydown', (e) => {
      if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA') return;
      wakeHud();

      if (e.code === 'Space' || e.code === 'ArrowRight') {
        e.preventDefault();
        goNext(false);
      } else if (e.code === 'ArrowLeft') {
        e.preventDefault();
        goPrev();
      } else if (e.key === 'm' || e.key === 'M') {
        toggleMute();
      } else if (e.key === 'f' || e.key === 'F') {
        toggleFavorite();
      } else if (e.key === 'p' || e.key === 'P' || e.key === 'k' || e.key === 'K') {
        togglePlayPause();
      } else if (e.key === 'z' || e.key === 'Z') {
        toggleFitMode();
      } else if (e.key === 'l' || e.key === 'L') {
        toggleDrawer();
      } else if (e.key === 'Escape' && el.body.classList.contains('drawer-open')) {
        toggleDrawer(false);
      }
    });
  }

  async function init() {
    bindEvents();
    loadYouTubeApi();
    state.clockTimer = setInterval(updateLocalClock, 30000);
    await loadCatalog();
    await goNext(false);
  }

  init();
})();

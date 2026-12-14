// CityPulse dashboard: the map (Episode 8) and live updates over SignalR (Episode 7).
(async () => {
  const colors = { Ok: '#22c55e', Warning: '#f59e0b', Critical: '#ef4444' };
  const units = { Traffic: 'vehicles/min', Air: 'PM2.5 µg/m³', Parking: '% full' };
  const markers = new Map();
  const states = new Map((await (await fetch('/api/states')).json()).map(s => [s.deviceId, s]));

  // ── Map ─────────────────────────────────────────────────────────────
  const cfg = await (await fetch('/maps/config')).json();
  const center = [77.6, 12.97];   // central Bengaluru (lon, lat)
  let setMarker;

  if (cfg.provider === 'azure') {
    await loadCss('https://atlas.microsoft.com/sdk/javascript/mapcontrol/3/atlas.min.css');
    await loadScript('https://atlas.microsoft.com/sdk/javascript/mapcontrol/3/atlas.min.js');
    // No subscription key in the browser: Azure Maps accepts an Entra token our server fetches.
    const map = new atlas.Map('map', {
      center, zoom: 11, style: 'grayscale_light',
      authOptions: {
        authType: 'anonymous',
        clientId: cfg.clientId,
        getToken: (resolve, reject) => fetch('/maps/token').then(r => r.text()).then(resolve, reject),
      },
    });
    await new Promise(r => map.events.add('ready', r));
    setMarker = s => {
      let m = markers.get(s.deviceId);
      if (!m) {
        m = new atlas.HtmlMarker({ position: [s.lon, s.lat] });
        map.markers.add(m);
        map.events.add('click', m, () => location.href = '/sensor/' + s.deviceId);
        markers.set(s.deviceId, m);
      }
      m.setOptions({ htmlContent: pin(s) });
    };
  } else {
    // On the laptop: Leaflet + OpenStreetMap tiles, no account needed.
    await loadCss('https://cdnjs.cloudflare.com/ajax/libs/leaflet/1.9.4/leaflet.min.css');
    await loadScript('https://cdnjs.cloudflare.com/ajax/libs/leaflet/1.9.4/leaflet.min.js');
    const map = L.map('map').setView([center[1], center[0]], 12);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 18, attribution: '&copy; OpenStreetMap contributors',
    }).addTo(map);
    setMarker = s => {
      let m = markers.get(s.deviceId);
      if (!m) {
        m = L.marker([s.lat, s.lon]).addTo(map).on('click', () => location.href = '/sensor/' + s.deviceId);
        markers.set(s.deviceId, m);
      }
      m.setIcon(L.divIcon({ html: pin(s), className: '', iconSize: [0, 0] }));
    };
  }
  states.forEach(setMarker);

  function pin(s) {
    const v = Math.round(s.value);
    return `<div class="pin lvl-${s.level.toLowerCase()}" title="${s.name}"><span>${v}</span></div>`;
  }

  // Alert times: the server doesn't know the viewer's time zone, so the browser formats them.
  document.querySelectorAll('time[data-at]').forEach(t => t.textContent = new Date(t.dataset.at).toTimeString().slice(0, 5));

  // ── Live updates ────────────────────────────────────────────────────
  const conn = new signalR.HubConnectionBuilder().withUrl('/hubs/city').withAutomaticReconnect().build();

  conn.on('state', list => {
    for (const s of list) { states.set(s.deviceId, s); setMarker(s); updateRow(s); }
    updateCounts();
  });

  conn.on('alert', a => {
    const li = document.createElement('li');
    li.className = 'lvl-' + a.level.toLowerCase() + ' fresh';
    const t = new Date(a.at);
    li.innerHTML = `<time>${t.toTimeString().slice(0, 5)}</time>`;
    li.append(a.message);
    const ul = document.getElementById('alerts');
    ul.prepend(li);
    while (ul.children.length > 12) ul.lastChild.remove();
  });

  conn.onreconnecting(() => live(false, 'reconnecting…'));
  conn.onreconnected(() => live(true, 'live'));
  try { await conn.start(); live(true, 'live'); } catch { live(false, 'offline'); }

  function updateRow(s) {
    document.getElementById('empty')?.remove();
    let row = document.getElementById('row-' + s.deviceId);
    if (!row) {
      row = document.createElement('tr');
      row.id = 'row-' + s.deviceId;
      row.innerHTML = `<td><span class="dot"></span><a href="/sensor/${s.deviceId}">${s.name}</a><small>${s.kind}</small></td><td class="num"><b></b><small>${units[s.kind]}</small></td>`;
      document.getElementById('devices').append(row);
    }
    row.className = 'lvl-' + s.level.toLowerCase() + ' flash';
    row.querySelector('b').textContent = (Math.round(s.value * 10) / 10).toString();
    setTimeout(() => row.classList.remove('flash'), 900);
  }

  function updateCounts() {
    const c = { Ok: 0, Warning: 0, Critical: 0 };
    states.forEach(s => c[s.level]++);
    document.getElementById('count-ok').textContent = c.Ok;
    document.getElementById('count-warning').textContent = c.Warning;
    document.getElementById('count-critical').textContent = c.Critical;
  }

  function live(on, text) {
    document.getElementById('live-dot').classList.toggle('on', on);
    document.getElementById('live-text').textContent = text;
  }

  function loadScript(src) {
    return new Promise((ok, fail) => { const s = document.createElement('script'); s.src = src; s.onload = ok; s.onerror = fail; document.head.append(s); });
  }
  function loadCss(href) {
    return new Promise(ok => { const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = href; l.onload = ok; l.onerror = ok; document.head.append(l); });
  }
})();

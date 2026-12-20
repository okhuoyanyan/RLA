/* =========================================================
   RL 总站 · rl.js
   背景声场 · 卡片图形 · 展开面板 · 跳转过场
   无依赖，原生 JS。
   ========================================================= */
(() => {
  'use strict';

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const body = document.body;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const finePointer = matchMedia('(hover: hover) and (pointer: fine)').matches;
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const lerp = (a, b, k) => a + (b - a) * k;
  const ease = (x) => 1 - Math.pow(1 - x, 3);
  const easeIO = (x) => (x < .5 ? 4 * x * x * x : 1 - Math.pow(-2 * x + 2, 3) / 2);
  const gauss = (x, m, s) => Math.exp(-((x - m) ** 2) / (2 * s * s));
  const sig = (z) => 1 / (1 + Math.exp(-z));
  const rgb = (c, a = 1) => `rgba(${c[0] | 0},${c[1] | 0},${c[2] | 0},${a})`;

  /* ---------------- 项目数据（入口链接集中在这里改） ---------------- */
  const PROJECTS = {
    rle: {
      index: 0, name: 'RLE', short: 'RLE',
      c1: [90, 209, 255], c2: [139, 123, 255],
      status: 'ALPHA · 0.3.0',
      sub: '一体化测量 · 校准 · 调音 · 虚拟声卡接管工作台',
      desc: '接好人工耳与耳机，左右耳自动测量，拟合 20 段 PEQ，并把 EQ 真正加到测试信号上复测。调好的声音再经 RLE AUDIO 虚拟声卡接管系统输出，送到你选择的真实 DAC。',
      feats: ['左右耳自动测量 · 20 段 PEQ 拟合与复测', '人声、乐器 14 条独立调音拉条', 'A / B / C / D 四槽方案一键热切', '时域 · 群延迟 · CSD 分析与调音报告'],
      platforms: [['Windows 10 / 11', 'x64'], ['版本 0.3.0', 'alpha'], ['数据仅存本机', '']],
      links: {
        detail: { url: null, host: '子站建设中' },
        download: { url: null, host: '子站建设中' },
      },
      soon: 'RLE 子站正在建设中，敬请期待',
    },
    rlp: {
      index: 1, name: 'RLP', short: 'RLPlayer',
      c1: [47, 227, 164], c2: [243, 210, 122],
      status: 'LIVE · 3.3.11',
      sub: '全平台 HiFi 播放器 · 声音的两种自由',
      desc: '把世界调低，把音乐打开。聆听模式简化一切，放心聆听；专业模式四套独立调音、20 段 PEQ、滤波、GPU 加速与音质监控，让每一个播放环节由你掌控。免费开源。',
      feats: ['聆听 / 专业双模式，一键转场', 'A–D 四套整套播放设置切换', '20 段 PEQ · 滤波 · GPU 加速', '79 张滤波器实测曲线公开可查'],
      platforms: [['Windows', '3.3.11'], ['macOS', '独立官网'], ['Android', '开发中'], ['GPL-3.0', '开源']],
      links: {
        detail: { url: 'https://rlplayer.rainlain.com/#listen/0', host: 'rlplayer.rainlain.com' },
        download: { url: 'https://rlplayer.rainlain.com/download.html', host: 'rlplayer.rainlain.com/download' },
      },
    },
    rlm: {
      index: 2, name: 'RLM', short: 'RLM 数据库',
      c1: [255, 106, 61], c2: [255, 179, 107],
      status: 'LIVE · 在线',
      sub: '专业音频数据库 · 中文古典音乐档案',
      desc: '让每部作品，都有迹可循。为中文读者建立的古典音乐知识档案：创作背景、结构、首演、演出、评价、名盘，以及每一条可追溯的来源。',
      feats: ['经独立核查的作品档案', '作品索引与作曲家名录', '首演 · 演出 · 评价 · 名盘', '每条信息附可追溯来源'],
      platforms: [['Web', '浏览器直接访问'], ['静态只读', ''], ['中文', '']],
      links: {
        detail: { url: 'https://rlmusic.rainlain.com/#/', host: 'rlmusic.rainlain.com' },
        download: { url: null, host: '下载通道筹备中' },
      },
      soon: 'RLM 下载通道筹备中，现可在线浏览全部档案',
    },
  };
  const KEYS = ['rle', 'rlp', 'rlm'];

  /* ---------------- SVG 工具 ---------------- */
  const NS = 'http://www.w3.org/2000/svg';
  let uidN = 0;
  const uid = (p) => `${p}${++uidN}`;
  function el(tag, attrs = {}, parent) {
    const n = document.createElementNS(NS, tag);
    for (const k in attrs) n.setAttribute(k, attrs[k]);
    if (parent) parent.appendChild(n);
    return n;
  }
  function linGrad(defs, id, c1, c2, attrs = {}) {
    const g = el('linearGradient', Object.assign({ id, x1: 0, y1: 0, x2: 1, y2: 0 }, attrs), defs);
    el('stop', { offset: 0, 'stop-color': rgb(c1) }, g);
    el('stop', { offset: 1, 'stop-color': rgb(c2) }, g);
    return g;
  }
  const f1 = (n) => n.toFixed(1);

  /* ---------------- 图形：RLE 测量 → 拟合 → 复核 ---------------- */
  function glyphRLE(p) {
    const svg = el('svg', { viewBox: '0 0 240 150', preserveAspectRatio: 'xMidYMid meet' });
    const defs = el('defs', {}, svg);
    const gL = uid('rleL'), gR = uid('rleR');
    linGrad(defs, gL, p.c1, p.c2);
    linGrad(defs, gR, p.c2, p.c1);

    const X0 = 16, X1 = 228, Y0 = 20, Y1 = 128, MID = 78, S = 3.1;
    const grid = el('g', { class: 'g-grid' }, svg);
    [20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000].forEach((f) => {
      const x = X0 + (Math.log10(f / 20) / 3) * (X1 - X0);
      el('line', { x1: f1(x), x2: f1(x), y1: Y0, y2: Y1 }, grid);
    });
    for (let i = 0; i < 5; i++) { const y = Y0 + i * ((Y1 - Y0) / 4); el('line', { x1: X0, x2: X1, y1: y, y2: y }, grid); }
    const lab = (x, y, t, anchor = 'start') => { const n = el('text', { x, y, class: 'g-label', 'text-anchor': anchor }, svg); n.textContent = t; return n; };
    lab(X0, Y1 + 11, '20'); lab((X0 + X1) / 2, Y1 + 11, '1k', 'middle'); lab(X1, Y1 + 11, '20k', 'end');
    const phaseText = lab(X0, Y0 - 7, 'SWEEP · L / R');
    const dbText = lab(X1, Y0 - 7, '±12 dB', 'end');
    dbText.style.opacity = .7;

    const target = (x) => 4.5 * sig((0.22 - x) * 16) + 7 * gauss(x, 0.7, 0.08) + 2.5 * gauss(x, 0.82, 0.04) - 9 * sig((x - 0.93) * 28) - 1;
    const raw = (x, s) => target(x) + 4.2 * Math.sin(x * 15 + s * 0.9) * gauss(x, 0.5, 0.32) + 2.2 * Math.sin(x * 37 + 1.1 + s) + 6 * gauss(x, 0.86 + s * 0.012, 0.025) - 5 * gauss(x, 0.62, 0.04) - 3 * sig((0.08 - x) * 30);
    const N = 72;
    const px = (x) => X0 + x * (X1 - X0);
    const py = (db) => clamp(MID - db * S, Y0 - 4, Y1 + 4);

    let d = '';
    for (let i = 0; i <= N; i++) { const x = i / N; d += (i ? 'L' : 'M') + f1(px(x)) + ' ' + f1(py(target(x))); }
    el('path', { d, class: 'g-target' }, svg);

    const glow = el('path', { class: 'g-glow', stroke: `url(#${gL})` }, svg);
    const curveR = el('path', { class: 'g-curve', stroke: `url(#${gR})`, 'stroke-width': 1.4, opacity: .75 }, svg);
    const curveL = el('path', { class: 'g-curve', stroke: `url(#${gL})` }, svg);
    const sweep = el('line', { y1: Y0, y2: Y1, stroke: rgb(p.c1, .55), 'stroke-width': 1 }, svg);
    const dot = el('circle', { r: 3, fill: '#fff' }, svg);
    const halo = el('circle', { r: 8, fill: rgb(p.c1, .25) }, svg);
    const bands = [0.12, 0.3, 0.46, 0.62, 0.74, 0.86].map((x) => ({ x, n: el('circle', { r: 2.8, fill: 'none', stroke: rgb(p.c2), 'stroke-width': 1.2 }, svg) }));

    let t = 0, lastPhase = '';
    function update(dt, energy) {
      t += dt * (1 + energy * 0.9);
      const T = 6.5, ph = (t % T) / T;
      let sweepX = 1, k = 0, alpha = 1, phase;
      if (ph < 0.42) { sweepX = ph / 0.42; phase = 'SWEEP · L / R'; }
      else if (ph < 0.78) { k = easeIO((ph - 0.42) / 0.36); phase = 'FIT · 20 PEQ'; }
      else { k = 1; phase = 'VERIFIED · Δ < 1 dB'; if (ph > 0.95) alpha = 1 - (ph - 0.95) / 0.05; }
      if (phase !== lastPhase) { phaseText.textContent = phase; lastPhase = phase; }

      let dL = '', dR = '';
      const lim = Math.max(1, Math.round(sweepX * N));
      for (let i = 0; i <= lim; i++) {
        const x = i / N;
        const jit = 0.3 * Math.sin(t * 9 + x * 50) * (1 - k * 0.8);
        const yl = py(lerp(raw(x, 0), target(x), k) + jit);
        const yr = py(lerp(raw(x, 1.7), target(x), k) - jit * 0.7 - 0.6 * (1 - k));
        dL += (i ? 'L' : 'M') + f1(px(x)) + ' ' + f1(yl);
        dR += (i ? 'L' : 'M') + f1(px(x)) + ' ' + f1(yr);
      }
      curveL.setAttribute('d', dL); glow.setAttribute('d', dL); curveR.setAttribute('d', dR);
      curveL.style.opacity = alpha; glow.style.opacity = 0.25 * alpha; curveR.style.opacity = 0.75 * alpha;

      const sx = px(sweepX), sy = py(raw(sweepX, 0));
      const sweepOn = ph < 0.42 ? 1 : 0;
      sweep.setAttribute('x1', f1(sx)); sweep.setAttribute('x2', f1(sx)); sweep.style.opacity = sweepOn;
      dot.setAttribute('cx', f1(sx)); dot.setAttribute('cy', f1(sy)); dot.style.opacity = sweepOn;
      halo.setAttribute('cx', f1(sx)); halo.setAttribute('cy', f1(sy)); halo.style.opacity = sweepOn * (0.6 + 0.4 * Math.sin(t * 12));
      bands.forEach((b, i) => {
        const a = clamp(k * 1.6 - i * 0.12, 0, 1) * alpha;
        b.n.setAttribute('cx', f1(px(b.x))); b.n.setAttribute('cy', f1(py(target(b.x))));
        b.n.setAttribute('r', f1(2.8 + (1 - ease(a)) * 5));
        b.n.style.opacity = a;
      });
    }
    update(0, 0);
    return { svg, update };
  }

  /* ---------------- 图形：RLP 唱片 + 环形频谱 ---------------- */
  function glyphRLP(p) {
    const svg = el('svg', { viewBox: '0 0 200 200', preserveAspectRatio: 'xMidYMid meet' });
    const defs = el('defs', {}, svg);
    const gLab = uid('rlpLab'), gSheen = uid('rlpSh'), gDisc = uid('rlpDisc');
    const rg = el('radialGradient', { id: gLab, cx: .35, cy: .3, r: .9 }, defs);
    el('stop', { offset: 0, 'stop-color': rgb(p.c2) }, rg);
    el('stop', { offset: 1, 'stop-color': rgb(p.c1) }, rg);
    const sh = el('linearGradient', { id: gSheen, x1: 0, y1: 0, x2: 1, y2: 1 }, defs);
    el('stop', { offset: 0, 'stop-color': '#fff', 'stop-opacity': .0 }, sh);
    el('stop', { offset: .5, 'stop-color': '#fff', 'stop-opacity': .35 }, sh);
    el('stop', { offset: 1, 'stop-color': '#fff', 'stop-opacity': 0 }, sh);
    const dg = el('radialGradient', { id: gDisc }, defs);
    el('stop', { offset: .4, 'stop-color': '#10151c' }, dg);
    el('stop', { offset: 1, 'stop-color': '#07090d' }, dg);

    const C = 100, R0 = 71, NB = 64;
    const pulse = el('circle', { cx: C, cy: C, r: R0 - 2, fill: 'none', stroke: rgb(p.c1, .5), 'stroke-width': 1 }, svg);
    const barsG = el('g', { 'stroke-linecap': 'round', 'stroke-width': 2.2 }, svg);
    const bars = [];
    for (let i = 0; i < NB; i++) {
      const j = i < NB / 2 ? i : NB - 1 - i;
      const m = j / (NB / 2);
      const col = [lerp(p.c1[0], p.c2[0], m), lerp(p.c1[1], p.c2[1], m), lerp(p.c1[2], p.c2[2], m)];
      const a = (i / NB) * Math.PI * 2 - Math.PI / 2;
      bars.push({ n: el('line', { stroke: rgb(col, .95) }, barsG), cos: Math.cos(a), sin: Math.sin(a), j, m, v: 0 });
    }
    el('circle', { cx: C, cy: C, r: 64, fill: `url(#${gDisc})`, stroke: 'rgba(255,255,255,.1)', 'stroke-width': .8 }, svg);
    const grooves = el('g', { fill: 'none' }, svg);
    for (let r = 60; r > 27; r -= 2.6) el('circle', { cx: C, cy: C, r: f1(r), stroke: `rgba(255,255,255,${(0.03 + ((r * 7) % 5) * 0.008).toFixed(3)})`, 'stroke-width': .6 }, grooves);
    el('path', { d: `M${C} ${C} L${C - 20} ${C - 61} A64 64 0 0 1 ${C + 42} ${C - 48} Z`, fill: `url(#${gSheen})`, opacity: .16 }, svg);
    el('path', { d: `M${C} ${C} L${C + 20} ${C + 61} A64 64 0 0 1 ${C - 42} ${C + 48} Z`, fill: `url(#${gSheen})`, opacity: .1 }, svg);
    const label = el('g', {}, svg);
    el('circle', { cx: C, cy: C, r: 22, fill: `url(#${gLab})` }, label);
    el('circle', { cx: C, cy: C, r: 17, fill: 'none', stroke: 'rgba(5,7,11,.25)', 'stroke-width': .6 }, label);
    const tx = el('text', { x: C, y: C - 8, 'text-anchor': 'middle', 'font-size': 5.4, 'font-weight': 700, fill: 'rgba(5,7,11,.75)', 'font-family': 'Segoe UI, Arial, sans-serif', 'letter-spacing': '.12em' }, label);
    tx.textContent = 'RLP';
    el('circle', { cx: C, cy: C + 13, r: 1.4, fill: 'rgba(5,7,11,.55)' }, label);
    el('circle', { cx: C, cy: C, r: 2.4, fill: '#05070b' }, svg);

    // 唱臂
    const arm = el('g', {}, svg);
    el('circle', { cx: 172, cy: 30, r: 6, fill: 'rgba(255,255,255,.08)', stroke: 'rgba(255,255,255,.25)', 'stroke-width': .8 }, arm);
    el('path', { d: 'M172 30 L150 92 L141 101', fill: 'none', stroke: 'rgba(255,255,255,.45)', 'stroke-width': 1.6, 'stroke-linecap': 'round', 'stroke-linejoin': 'round' }, arm);
    el('rect', { x: 136, y: 98, width: 9, height: 5, rx: 1.2, fill: rgb(p.c2, .9), transform: 'rotate(45 140.5 100.5)' }, arm);

    let t = 0, rot = 0;
    function update(dt, energy) {
      t += dt;
      rot = (rot + dt * (36 + energy * 60)) % 360;
      label.setAttribute('transform', `rotate(${rot.toFixed(2)} ${C} ${C})`);
      arm.setAttribute('transform', `rotate(${(-2 + Math.sin(t * .7) * .8 - energy * 2).toFixed(2)} 172 30)`);
      const bp = (t * (112 / 60)) % 1;
      const beat = Math.exp(-bp * 6);
      const k = Math.min(1, dt * 14);
      for (const b of bars) {
        const n = 0.5 + 0.5 * Math.sin(t * 3.1 + b.j * 0.7) * Math.sin(t * 1.7 + b.j * 0.31 + 1.2);
        const tgt = (0.2 + 0.8 * n) * (1 - b.m * 0.5) + beat * (1 - b.m) * 0.7;
        b.v += (tgt - b.v) * (dt ? k : 1);
        const len = 2 + b.v * 22 * (0.85 + energy * 0.45);
        b.n.setAttribute('x1', f1(C + b.cos * R0)); b.n.setAttribute('y1', f1(C + b.sin * R0));
        b.n.setAttribute('x2', f1(C + b.cos * (R0 + len))); b.n.setAttribute('y2', f1(C + b.sin * (R0 + len)));
      }
      pulse.setAttribute('r', f1(R0 - 2 + beat * 6));
      pulse.style.opacity = (beat * 0.7).toFixed(3);
    }
    update(0, 0);
    return { svg, update };
  }

  /* ---------------- 图形：RLM 五线谱 + 档案索引 ---------------- */
  function glyphRLM(p) {
    const svg = el('svg', { viewBox: '0 0 240 150', preserveAspectRatio: 'xMidYMid meet' });
    const defs = el('defs', {}, svg);
    const mId = uid('rlmMask'), fId = uid('rlmFade'), hId = uid('rlmHi');
    const fade = el('linearGradient', { id: fId, x1: 0, x2: 1, y1: 0, y2: 0 }, defs);
    [[0, 0], [.16, 1], [.84, 1], [1, 0]].forEach(([o, a]) => el('stop', { offset: o, 'stop-color': '#fff', 'stop-opacity': a }, fade));
    const mask = el('mask', { id: mId, maskUnits: 'userSpaceOnUse', x: 0, y: 0, width: 240, height: 150 }, defs);
    el('rect', { x: 0, y: 0, width: 240, height: 150, fill: `url(#${fId})` }, mask);
    const hi = el('linearGradient', { id: hId, gradientUnits: 'userSpaceOnUse', x1: 0, x2: 60, y1: 0, y2: 0 }, defs);
    el('stop', { offset: 0, 'stop-color': '#fff', 'stop-opacity': .1 }, hi);
    el('stop', { offset: .5, 'stop-color': rgb(p.c1), 'stop-opacity': .95 }, hi);
    el('stop', { offset: 1, 'stop-color': '#fff', 'stop-opacity': .1 }, hi);

    const lab = el('text', { x: 120, y: 26, class: 'g-label', 'text-anchor': 'middle' }, svg);
    lab.textContent = 'OPUS · PREMIERE · RECORDING · SOURCE';

    const g = el('g', { mask: `url(#${mId})` }, svg);
    const LINES = [44, 54, 64, 74, 84];
    const staff = LINES.map(() => el('path', { class: 'g-staff' }, g));
    const bar1 = el('line', { stroke: 'rgba(255,255,255,.22)', 'stroke-width': .8 }, g);
    const bar2 = el('line', { stroke: 'rgba(255,255,255,.22)', 'stroke-width': .8 }, g);
    el('line', { x1: 120, x2: 120, y1: 36, y2: 94, stroke: rgb(p.c1, .35), 'stroke-width': 1, 'stroke-dasharray': '2 3' }, g);

    const seq = [2, 4, 6, 5, 7, 9, 8, 6, 3, 1, 4, 5, 7, 6, 4, 2];
    let si = 0;
    const notes = [];
    for (let i = 0; i < 9; i++) {
      const grp = el('g', {}, g);
      const col = i % 2 ? p.c2 : p.c1;
      notes.push({
        x: 8 + i * 28, step: seq[si++ % seq.length], grp,
        head: el('ellipse', { rx: 4.8, ry: 3.4, fill: rgb(col) }, grp),
        stem: el('line', { stroke: rgb(col), 'stroke-width': 1.1 }, grp),
        ledger: el('line', { stroke: 'rgba(255,255,255,.35)', 'stroke-width': .8 }, grp),
      });
    }

    const rowsG = el('g', {}, svg);
    const widths = [[34, 52, 22, 40, 30], [48, 26, 38, 54], [28, 44, 36, 24, 46]];
    widths.forEach((row, r) => {
      let x = 16;
      row.forEach((w) => { el('rect', { x, y: 106 + r * 11, width: w, height: 3.4, rx: 1.7, fill: `url(#${hId})` }, rowsG); x += w + 8; });
    });

    let t = 0, off = 0;
    const wave = (x, e) => Math.sin(x * 0.035 + t * 1.1) * (1.4 + e * 1.6);
    function update(dt, energy) {
      t += dt;
      const sp = 16 * (1 + energy * 1.4);
      off = (off + dt * sp) % 120;
      LINES.forEach((y, i) => {
        let d = '';
        for (let x = 0; x <= 240; x += 12) d += (x ? 'L' : 'M') + x + ' ' + f1(y + wave(x, energy) * (0.6 + i * 0.1));
        staff[i].setAttribute('d', d);
      });
      [bar1, bar2].forEach((b, i) => {
        const x = ((i * 120 - off) % 240 + 240) % 240;
        b.setAttribute('x1', f1(x)); b.setAttribute('x2', f1(x));
        b.setAttribute('y1', f1(44 + wave(x, energy) * .6)); b.setAttribute('y2', f1(84 + wave(x, energy)));
      });
      for (const n of notes) {
        n.x -= dt * sp;
        if (n.x < -10) { n.x += 252; n.step = seq[si++ % seq.length]; }
        const y = 84 - n.step * 5 + wave(n.x, energy) * 0.8;
        const lit = gauss(n.x, 120, 26);
        n.head.setAttribute('cx', f1(n.x)); n.head.setAttribute('cy', f1(y));
        n.head.setAttribute('transform', `rotate(-22 ${f1(n.x)} ${f1(y)})`);
        const up = n.step < 4;
        const sx = up ? n.x + 4.3 : n.x - 4.3;
        n.stem.setAttribute('x1', f1(sx)); n.stem.setAttribute('x2', f1(sx));
        n.stem.setAttribute('y1', f1(y)); n.stem.setAttribute('y2', f1(up ? y - 24 : y + 24));
        const led = n.step <= -1 || n.step >= 10;
        n.ledger.style.opacity = led ? 1 : 0;
        if (led) { n.ledger.setAttribute('x1', f1(n.x - 8)); n.ledger.setAttribute('x2', f1(n.x + 8)); n.ledger.setAttribute('y1', f1(y)); n.ledger.setAttribute('y2', f1(y)); }
        n.grp.style.opacity = (0.45 + 0.55 * lit).toFixed(3);
        const s = 1 + lit * 0.25 * (1 + energy);
        n.head.setAttribute('rx', f1(4.8 * s)); n.head.setAttribute('ry', f1(3.4 * s));
      }
      hi.setAttribute('gradientTransform', `translate(${f1(((t * 70) % 300) - 60)} 0)`);
    }
    update(0, 0);
    return { svg, update };
  }

  const GLYPHS = { rle: glyphRLE, rlp: glyphRLP, rlm: glyphRLM };

  /* ---------------- 背景声场 ---------------- */
  const field = (() => {
    const cv = $('#field');
    const ctx = cv.getContext('2d');
    const pal = KEYS.map((k) => PROJECTS[k].c1);
    const cur = pal.map((c) => c.slice());
    let w = 0, h = 0, dpr = 1, energy = 0, pe = 0, px = -9999, lastMove = 0;
    let focus = -1;
    let parts = [];

    function resize() {
      w = innerWidth; h = innerHeight;
      dpr = Math.min(window.devicePixelRatio || 1, w * h > 2.4e6 ? 1 : 1.5);
      cv.width = Math.round(w * dpr); cv.height = Math.round(h * dpr);
      const n = Math.round(clamp((w * h) / 26000, 24, 70));
      parts = Array.from({ length: n }, () => ({ x: Math.random() * w, y: Math.random() * h, v: 6 + Math.random() * 16, r: Math.random() < .2 ? 2 : 1.2, a: .15 + Math.random() * .35, f: 1 + Math.random() * 2, s: Math.random() * 6 }));
    }
    function draw(dt, t) {
      const tgt = focus < 0 ? pal : [0, 1, 2].map((i) => i === focus ? pal[focus] : pal[i].map((v, j) => lerp(v, pal[focus][j], .72)));
      const kc = Math.min(1, dt * 2.6);
      for (let i = 0; i < 3; i++) for (let j = 0; j < 3; j++) cur[i][j] += (tgt[i][j] - cur[i][j]) * kc;
      energy += ((focus < 0 ? 0 : 1) - energy) * Math.min(1, dt * 2.2);
      pe += ((performance.now() - lastMove < 1200 ? 1 : 0) - pe) * Math.min(1, dt * 2);

      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, w, h);
      ctx.globalCompositeOperation = 'lighter';

      const portrait = h > w * 1.1;
      const lines = w < 700 ? 6 : 9;
      const mid = (lines - 1) / 2;
      const amp = Math.min(h, w) * 0.058 * (1 + energy * 0.5);
      const cy = portrait ? h * 0.6 : h * 0.64;
      const spread = portrait ? h * 0.2 : h * 0.15;
      const step = w < 700 ? 8 : 6;
      const grad = ctx.createLinearGradient(0, 0, w, 0);
      grad.addColorStop(0, rgb(cur[0])); grad.addColorStop(.5, rgb(cur[1])); grad.addColorStop(1, rgb(cur[2]));
      ctx.strokeStyle = grad;
      for (let l = 0; l < lines; l++) {
        const off = (l - mid) / (lines - 1);
        const base = cy + off * spread * 2;
        ctx.beginPath();
        for (let x = -step; x <= w + step; x += step) {
          const xn = x / w;
          const env = 0.25 + 0.75 * Math.sin(Math.PI * clamp(xn, 0, 1));
          let y = base + env * amp * (
            Math.sin(xn * 5.2 + t * 0.55 + l * 0.42) * 0.9 +
            Math.sin(xn * 11.3 - t * 0.8 + l * 0.9) * 0.45 +
            Math.sin(xn * 23 + t * 1.6 + l * 1.7) * 0.16 * (1 + energy * 2));
          if (pe > 0.01) { const d = (x - px) / (w * 0.1); y += Math.exp(-d * d) * pe * amp * 0.8 * Math.sin(t * 4 + l * 0.6 + xn * 18); }
          x === -step ? ctx.moveTo(x, y) : ctx.lineTo(x, y);
        }
        const centre = 1 - Math.abs(off) * 2;
        ctx.globalAlpha = (0.05 + 0.22 * centre) * (0.85 + energy * 0.35);
        ctx.lineWidth = l === Math.round(mid) ? 1.7 : 1;
        ctx.stroke();
        if (l === Math.round(mid)) { ctx.globalAlpha = 0.05 + energy * 0.04; ctx.lineWidth = 9; ctx.stroke(); }
      }
      ctx.globalAlpha = 1;
      for (const q of parts) {
        q.y -= q.v * dt; q.x += Math.sin(t * 0.3 + q.s) * 0.12;
        if (q.y < -4) { q.y = h + 4; q.x = Math.random() * w; }
        const a = q.a * (0.45 + 0.55 * Math.sin(t * q.f + q.s));
        ctx.fillStyle = `rgba(255,255,255,${Math.max(0, a).toFixed(3)})`;
        ctx.fillRect(q.x, q.y, q.r, q.r);
      }
      ctx.globalCompositeOperation = 'source-over';
    }
    resize();
    addEventListener('resize', resize, { passive: true });
    return {
      draw,
      setFocus(i) { focus = i; },
      pointer(x) { px = x; lastMove = performance.now(); },
    };
  })();

  /* ---------------- 卡片 ---------------- */
  const deck = $('#deck');
  const cards = $$('.card', deck);
  const cardOf = (k) => cards.find((c) => c.dataset.key === k);
  const cardGlyphs = cards.map((card) => {
    const key = card.dataset.key;
    const g = GLYPHS[key](PROJECTS[key]);
    $('.card-glyph', card).appendChild(g.svg);
    return { card, g, e: 0 };
  });

  let hot = null, lockHot = false;
  const cursorLight = $('#cursorLight');
  function setFocus(key) {
    if (key) {
      body.dataset.focus = key;
      field.setFocus(PROJECTS[key].index);
      cursorLight.style.setProperty('--cl', PROJECTS[key].c1.join(' '));
    } else {
      delete body.dataset.focus;
      field.setFocus(-1);
      cursorLight.style.removeProperty('--cl');
    }
  }
  function setHot(card, force) {
    if ((lockHot && !force) || hot === card) return;
    if (hot) { hot.classList.remove('is-hot'); hot.querySelector('.card-shell').style.removeProperty('--rx'); hot.querySelector('.card-shell').style.removeProperty('--ry'); }
    hot = card || null;
    if (hot) { hot.classList.add('is-hot'); deck.classList.add('has-hot'); setFocus(hot.dataset.key); }
    else { deck.classList.remove('has-hot'); setFocus(null); }
  }

  cards.forEach((card) => {
    const shell = $('.card-shell', card);
    card.addEventListener('pointerenter', (e) => { if (e.pointerType !== 'touch') setHot(card); });
    card.addEventListener('pointermove', (e) => {
      if (!finePointer || reduce || lockHot || e.pointerType === 'touch') return;
      if (hot !== card) setHot(card);
      const r = shell.getBoundingClientRect();
      const x = (e.clientX - r.left) / r.width, y = (e.clientY - r.top) / r.height;
      shell.style.setProperty('--ry', ((x - 0.5) * 9).toFixed(2) + 'deg');
      shell.style.setProperty('--rx', ((0.5 - y) * 7).toFixed(2) + 'deg');
      shell.style.setProperty('--mx', (x * 100).toFixed(1) + '%');
      shell.style.setProperty('--my', (y * 100).toFixed(1) + '%');
    });
    card.addEventListener('pointerdown', () => card.classList.add('is-press'));
    ['pointerup', 'pointercancel', 'pointerleave'].forEach((ev) => card.addEventListener(ev, () => card.classList.remove('is-press')));
    card.addEventListener('click', () => openSheet(card.dataset.key));
    card.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); openSheet(card.dataset.key); }
    });
    card.addEventListener('focus', () => setHot(card));
  });
  deck.addEventListener('pointerleave', (e) => { if (e.pointerType !== 'touch') setHot(null); });
  deck.addEventListener('focusout', (e) => { if (!deck.contains(e.relatedTarget)) setHot(null); });

  /* ---------------- 入口面板 ---------------- */
  const sheet = $('#sheet');
  const sheetBg = $('#sheetBg');
  const panel = $('#sheetPanel');
  const sheetGlyphBox = $('#sheetGlyph');
  const S = { open: false, busy: false, key: null, glyph: null, pendingClose: false, returnFocus: null };
  const DUR_OPEN = reduce ? 1 : 860;
  const DUR_CLOSE = reduce ? 1 : 700;

  function actHTML(p, kind, delay) {
    const l = p.links[kind];
    const isDl = kind === 'download';
    const k = isDl ? '02 · DOWNLOAD' : '01 · DETAILS';
    const t = isDl ? '下载页面' : '详情介绍';
    const arrow = isDl ? '↓' : '↗';
    const cls = `act ${isDl ? '' : 'act-primary'} ${l.url ? '' : 'is-soon'}`;
    const href = l.url || '#';
    return `<a class="${cls}" href="${href}" data-kind="${kind}" style="--rd:${delay}s"${l.url ? '' : ' aria-disabled="true"'}><span class="act-k">${k}</span><span class="act-t">${t}</span><span class="act-s">${l.host}</span><i class="act-arrow" aria-hidden="true">${arrow}</i></a>`;
  }
  function fillSheet(key) {
    const p = PROJECTS[key];
    const c1 = rgb(p.c1), c2 = rgb(p.c2);
    [sheetBg, panel].forEach((n) => { n.style.setProperty('--c1', c1); n.style.setProperty('--c2', c2); });
    $('#sheetGhost').textContent = p.name;
    $('#sheetIdx').textContent = `0${p.index + 1} / 03`;
    $('#sheetStatus').textContent = p.status;
    $('#sheetName').textContent = p.name;
    $('#sheetSub').textContent = p.sub;
    $('#sheetDesc').textContent = p.desc;
    $('#sheetFeats').innerHTML = p.feats.map((f, i) => `<li style="--rd:${(0.4 + i * 0.05).toFixed(2)}s"><b>${String(i + 1).padStart(2, '0')}</b><span>${f}</span></li>`).join('');
    $('#sheetPlat').innerHTML = p.platforms.map(([n, s]) => `<span>${n}${s ? `<small>${s}</small>` : ''}</span>`).join('');
    $('#sheetActions').innerHTML = actHTML(p, 'detail', 0.56) + actHTML(p, 'download', 0.63);
    const delays = { '.sheet-meta': .2, '.sheet-name': .25, '.sheet-sub': .3, '.sheet-desc': .35, '.sheet-plat': .52 };
    for (const s in delays) $(s, panel).style.setProperty('--rd', delays[s] + 's');
    $('.sheet-close', panel).style.setProperty('--rd', '.45s');
    sheetGlyphBox.innerHTML = '';
    S.glyph = GLYPHS[key](p);
    sheetGlyphBox.appendChild(S.glyph.svg);
    bindActs();
  }
  const rectKF = (r, radius) => ({ left: r.left + 'px', top: r.top + 'px', width: r.width + 'px', height: r.height + 'px', borderRadius: radius });

  function openSheet(key, { push = true } = {}) {
    if (S.open || S.busy || !PROJECTS[key]) return;
    const card = cardOf(key);
    const shell = $('.card-shell', card);
    S.open = true; S.busy = true; S.key = key;
    S.returnFocus = document.activeElement;
    lockHot = false; setHot(card, true); lockHot = true;
    fillSheet(key);

    const from = shell.getBoundingClientRect();
    const fromR = getComputedStyle(shell).borderRadius;
    sheet.classList.add('is-animating');
    const to = panel.getBoundingClientRect();
    const toR = getComputedStyle(sheetBg).borderRadius;

    card.classList.add('is-source');
    body.classList.add('sheet-open');
    sheet.setAttribute('aria-hidden', 'false');
    requestAnimationFrame(() => sheet.classList.add('is-open'));
    const anim = sheetBg.animate([rectKF(from, fromR), rectKF(to, toR)], { duration: DUR_OPEN, easing: 'cubic-bezier(.16,1,.3,1)' });
    setTimeout(() => sheet.classList.add('is-revealed'), reduce ? 0 : 240);
    anim.finished.then(() => {
      sheet.classList.remove('is-animating');
      S.busy = false;
      const close = $('.sheet-close', panel);
      close.focus({ preventScroll: true });
      if (S.pendingClose) { S.pendingClose = false; doClose(); }
    });
    if (push) history.pushState({ rlSheet: key }, '', '#' + key);
  }

  function closeSheet() {
    if (!S.open) return;
    if (history.state && history.state.rlSheet) { history.back(); return; }
    if (S.busy) { S.pendingClose = true; return; }
    doClose();
  }

  function doClose() {
    if (!S.open || S.busy) return;
    S.busy = true;
    const card = cardOf(S.key);
    const shell = $('.card-shell', card);
    sheet.classList.add('is-leaving');
    setTimeout(() => {
      const from = sheetBg.getBoundingClientRect();
      const fromR = getComputedStyle(sheetBg).borderRadius;
      const to = shell.getBoundingClientRect();
      const toR = getComputedStyle(shell).borderRadius;
      sheet.classList.add('is-animating');
      sheet.classList.remove('is-open', 'is-revealed');
      body.classList.remove('sheet-open');
      const anim = sheetBg.animate([rectKF(from, fromR), rectKF(to, toR)], { duration: DUR_CLOSE, easing: 'cubic-bezier(.7,0,.18,1)', fill: 'forwards' });
      anim.finished.then(() => {
        card.style.transition = 'opacity .24s linear';
        card.classList.remove('is-source');
        const fade = sheetBg.animate([{ opacity: 1 }, { opacity: 0 }], { duration: reduce ? 1 : 260, easing: 'linear', fill: 'forwards' });
        fade.finished.then(() => {
          sheet.classList.remove('is-animating', 'is-leaving');
          sheet.setAttribute('aria-hidden', 'true');
          anim.cancel(); fade.cancel();
          card.style.transition = '';
          sheetGlyphBox.innerHTML = ''; S.glyph = null;
          S.open = false; S.busy = false; S.key = null;
          lockHot = false;
          const rf = S.returnFocus;
          if (rf && rf.classList && rf.classList.contains('card') && rf.matches(':focus-visible, .card')) rf.focus({ preventScroll: true });
          if (!finePointer) setHot(null);
          else if (!card.matches(':hover')) setHot(null);
        });
      });
    }, reduce ? 0 : 190);
  }

  sheet.addEventListener('click', (e) => { if (e.target.closest('[data-close]')) closeSheet(); });

  addEventListener('popstate', (e) => {
    const k = e.state && e.state.rlSheet;
    if (k && !S.open) openSheet(k, { push: false });
    else if (!k && S.open) { if (S.busy) S.pendingClose = true; else doClose(); }
  });

  // 焦点圈在面板内
  panel.addEventListener('keydown', (e) => {
    if (e.key !== 'Tab') return;
    const f = $$('a[href], button', panel).filter((n) => n.offsetParent !== null);
    if (!f.length) return;
    const first = f[0], last = f[f.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  });

  /* ---------------- 按钮：磁吸 + 跳转过场 ---------------- */
  const warp = $('#warp');
  let warpAnim = null;
  function bindActs() {
    $$('.act', panel).forEach((a) => {
      if (finePointer && !reduce) {
        a.addEventListener('pointermove', (e) => {
          const r = a.getBoundingClientRect();
          const x = e.clientX - r.left, y = e.clientY - r.top;
          a.style.setProperty('--ax', (x / r.width * 100).toFixed(1) + '%');
          a.style.setProperty('--ay', (y / r.height * 100).toFixed(1) + '%');
          a.style.transform = `translate(${((x / r.width - .5) * 10).toFixed(2)}px, ${((y / r.height - .5) * 8).toFixed(2)}px)`;
        });
        a.addEventListener('pointerleave', () => { a.style.transform = ''; });
      }
      a.addEventListener('click', (e) => {
        const p = PROJECTS[S.key];
        const l = p.links[a.dataset.kind];
        if (!l.url) { e.preventDefault(); toast(p.soon || '即将开放', p); shake(a); return; }
        if (e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || e.button !== 0) return;
        e.preventDefault();
        const r = a.getBoundingClientRect();
        const x = e.clientX || r.left + r.width / 2, y = e.clientY || r.top + r.height / 2;
        warpTo(l.url, p, a.dataset.kind === 'download' ? '下载页面' : '详情介绍', x, y);
      });
    });
  }
  function shake(a) {
    a.animate([{ translate: '0 0' }, { translate: '-6px 0' }, { translate: '5px 0' }, { translate: '-3px 0' }, { translate: '0 0' }], { duration: 420, easing: 'ease-out' });
  }
  function warpTo(url, p, label, x, y) {
    warp.style.setProperty('--c1', rgb(p.c1));
    warp.style.setProperty('--wx', x + 'px');
    warp.style.setProperty('--wy', y + 'px');
    $('#warpK').textContent = 'NOW ENTERING';
    $('#warpT').textContent = `${p.short} · ${label}`;
    const R = Math.hypot(Math.max(x, innerWidth - x), Math.max(y, innerHeight - y)) + 20;
    warp.classList.add('is-on');
    warpAnim = warp.animate(
      [{ clipPath: `circle(0px at ${x}px ${y}px)` }, { clipPath: `circle(${R}px at ${x}px ${y}px)` }],
      { duration: reduce ? 1 : 900, easing: 'cubic-bezier(.7,0,.2,1)', fill: 'forwards' }
    );
    warpAnim.finished.then(() => setTimeout(() => { location.href = url; }, reduce ? 0 : 260));
  }
  addEventListener('pageshow', (e) => {
    if (warpAnim) { warpAnim.cancel(); warpAnim = null; }
    warp.classList.remove('is-on');
    if (e.persisted) body.classList.add('is-ready');
  });

  /* ---------------- 提示 ---------------- */
  const toastEl = $('#toast');
  let toastT = 0;
  function toast(msg, p) {
    toastEl.style.setProperty('--tc', p ? rgb(p.c1) : '#fff');
    toastEl.innerHTML = `<b>${p ? p.name : 'RL'}</b>${msg.replace(/^RL[EPM]\s*/, '')}`;
    toastEl.classList.remove('is-on');
    void toastEl.offsetWidth;
    toastEl.classList.add('is-on');
    clearTimeout(toastT);
    toastT = setTimeout(() => toastEl.classList.remove('is-on'), 2600);
  }

  /* ---------------- 键盘 ---------------- */
  addEventListener('keydown', (e) => {
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === 'Escape') { if (S.open) { e.preventDefault(); closeSheet(); } return; }
    if (S.open) return;
    const n = { '1': 0, '2': 1, '3': 2 }[e.key];
    if (n !== undefined) { e.preventDefault(); const c = cards[n]; c.focus({ preventScroll: true }); openSheet(c.dataset.key); return; }
    if (e.key === 'ArrowRight' || e.key === 'ArrowDown' || e.key === 'ArrowLeft' || e.key === 'ArrowUp') {
      const i = cards.indexOf(document.activeElement);
      const dir = (e.key === 'ArrowRight' || e.key === 'ArrowDown') ? 1 : -1;
      const next = cards[i < 0 ? (dir > 0 ? 0 : 2) : (i + dir + 3) % 3];
      e.preventDefault(); next.focus({ preventScroll: true });
    }
  });

  /* ---------------- 指针光 ---------------- */
  let cx = innerWidth / 2, cy = innerHeight / 2, tx = cx, ty = cy;
  addEventListener('pointermove', (e) => {
    tx = e.clientX; ty = e.clientY;
    field.pointer(e.clientX);
    if (finePointer && e.pointerType === 'mouse' && !body.classList.contains('has-pointer')) { cx = tx; cy = ty; body.classList.add('has-pointer'); }
  }, { passive: true });
  document.documentElement.addEventListener('pointerleave', () => body.classList.remove('has-pointer'));

  /* ---------------- 主循环 ---------------- */
  let last = performance.now(), T = 0;
  const speed = reduce ? 0.15 : 1;
  function frame(now) {
    const dt = Math.min(0.05, (now - last) / 1000) * speed;
    last = now; T += dt;
    field.draw(dt, T);
    if (!S.open || S.busy) {
      for (const c of cardGlyphs) {
        const target = c.card === hot ? 1 : 0;
        c.e += (target - c.e) * Math.min(1, dt * 4);
        c.g.update(dt, c.e);
      }
    }
    if (S.glyph) S.glyph.update(dt, 0.6);
    if (body.classList.contains('has-pointer')) {
      cx += (tx - cx) * Math.min(1, dt * 7 / speed); cy += (ty - cy) * Math.min(1, dt * 7 / speed);
      cursorLight.style.transform = `translate3d(${cx.toFixed(1)}px, ${cy.toFixed(1)}px, 0)`;
    }
    requestAnimationFrame(frame);
  }

  /* ---------------- 启动 ---------------- */
  const initial = (location.hash || '').slice(1).toLowerCase();
  if (PROJECTS[initial]) history.replaceState(null, '', location.pathname + location.search);
  requestAnimationFrame(() => requestAnimationFrame(() => {
    body.classList.remove('is-loading');
    body.classList.add('is-ready');
    requestAnimationFrame(frame);
    if (PROJECTS[initial]) setTimeout(() => openSheet(initial), reduce ? 0 : 1500);
  }));
})();

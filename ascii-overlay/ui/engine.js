/* ---------- Engine: no page access except a scratch canvas for measuring glyphs ---------- */
const MONO = 'Consolas,Menlo,"DejaVu Sans Mono","Courier New",monospace';
const DOTS = '"Segoe UI Symbol","Apple Symbols","Noto Sans Symbols 2","DejaVu Sans",' + MONO;
const BLANK = '⠀';
// Classic 70-step shading ramp, heavy to light. The backtick is swapped for "=" because it would end a code block.
const RAMP70 = '$@B%8&WM#*oahkbdpqwmZO0QLCJUYXzcvunxrjft/\\|()1{}[]?-_+=~<>i!lI;:,"^\'. ';
const clamp = v => v < 0 ? 0 : v > 1 ? 1 : v;

// Running sums let any rectangle be averaged exactly, so fine lines survive shrinking.
function makeSource(data, w, h, isText) {
  const S = new Float64Array((w + 1) * (h + 1)), A = new Float64Array((w + 1) * (h + 1));
  const hist = new Float64Array(256); let total = 0;
  for (let y = 0; y < h; y++) {
    let rs = 0, ra = 0;
    for (let x = 0; x < w; x++) {
      const i = (y * w + x) * 4, a = data[i + 3] / 255;
      const l = (0.299 * data[i] + 0.587 * data[i + 1] + 0.114 * data[i + 2]) / 255;
      rs += l * a; ra += a; hist[Math.round(l * 255)] += a; total += a;
      const k = (y + 1) * (w + 1) + x + 1;
      S[k] = S[k - w - 1] + rs; A[k] = A[k - w - 1] + ra;
    }
  }
  const pct = p => { let c = 0; for (let i = 0; i < 256; i++) { c += hist[i]; if (c >= total * p) return i / 255; } return 1; };
  let lo = pct(.01), hi = pct(.99);
  if (hi - lo < .04) { lo = 0; hi = 1; }
  return { w, h, S, A, lo, hi, isText };
}

function sample(src, gw, gh) {
  const L = new Float32Array(gw * gh), A = new Float32Array(gw * gh), W = src.w + 1;
  // Bilinear lookup in the running sums handles edges that fall between pixels.
  const at = (T, x, y) => {
    const x0 = Math.min(x | 0, src.w - 1), y0 = Math.min(y | 0, src.h - 1), fx = x - x0, fy = y - y0, i = y0 * W + x0;
    return (T[i] * (1 - fx) + T[i + 1] * fx) * (1 - fy) + (T[i + W] * (1 - fx) + T[i + W + 1] * fx) * fy;
  };
  const sx = src.w / gw, sy = src.h / gh, area = sx * sy;
  for (let y = 0; y < gh; y++) for (let x = 0; x < gw; x++) {
    const a = x * sx, b = y * sy, c = a + sx, d = b + sy, i = y * gw + x;
    const al = at(src.A, c, d) - at(src.A, a, d) - at(src.A, c, b) + at(src.A, a, b);
    const s = at(src.S, c, d) - at(src.S, a, d) - at(src.S, c, b) + at(src.S, a, b);
    A[i] = clamp(al / area); L[i] = al > 1e-6 ? s / al : 0;
  }
  return { L, A };
}

function blur(src, w, h, r) {
  let a = src;
  for (const [n, m, step, jump] of [[w, h, 1, w], [h, w, w, 1]]) {
    const out = new Float32Array(a.length);
    for (let j = 0; j < m; j++) {
      const o = j * jump; let sum = 0, cnt = 0;
      for (let i = 0; i < Math.min(r, n); i++) { sum += a[o + i * step]; cnt++; }
      for (let i = 0; i < n; i++) {
        if (i + r < n) { sum += a[o + (i + r) * step]; cnt++; }
        if (i - r - 1 >= 0) { sum -= a[o + (i - r - 1) * step]; cnt--; }
        out[o + i * step] = sum / cnt;
      }
    }
    a = out;
  }
  return a;
}

// Returns how much "ink" (lit character) each sample should get, 0 to 1.
function inkMap(src, gw, gh, o) {
  const { L, A } = sample(src, gw, gh), n = L.length;
  if (src.isText) { if (o.invert) for (let i = 0; i < n; i++) A[i] = 1 - A[i]; return A; }
  const span = src.hi - src.lo;
  for (let i = 0; i < n; i++) L[i] = clamp((L[i] - src.lo) / span);
  if (o.local) { const b = blur(L, gw, gh, Math.max(2, Math.round(gw / 10))); for (let i = 0; i < n; i++) L[i] += o.local * 1.4 * (L[i] - b[i]); }
  if (o.sharp) { const b = blur(L, gw, gh, 1); for (let i = 0; i < n; i++) L[i] += o.sharp * 2.5 * (L[i] - b[i]); }
  const lit = (o.theme === 'dark') !== !!o.invert, c = 2 ** (o.contrast * 1.6);
  const out = new Float32Array(n);
  for (let i = 0; i < n; i++) {
    const v = clamp((L[i] - .5) * c + .5 + o.bright * .5);
    out[i] = Math.pow(lit ? v : 1 - v, 1.25);
  }
  if (o.edges) for (let y = 0; y < gh; y++) for (let x = 0; x < gw; x++) {
    const p = (dx, dy) => clamp(L[Math.min(gh - 1, Math.max(0, y + dy)) * gw + Math.min(gw - 1, Math.max(0, x + dx))]);
    const gx = p(1,-1) + 2*p(1,0) + p(1,1) - p(-1,-1) - 2*p(-1,0) - p(-1,1);
    const gy = p(-1,1) + 2*p(0,1) + p(1,1) - p(-1,-1) - 2*p(0,-1) - p(1,-1);
    const e = clamp(Math.hypot(gx, gy) * .75 - .12), i = y * gw + x;
    out[i] = out[i] * (1 - o.edges) + e * o.edges;
  }
  for (let i = 0; i < n; i++) out[i] *= A[i];
  return out;
}

const BAYER = [0,32,8,40,2,34,10,42,48,16,56,24,50,18,58,26,12,44,4,36,14,46,6,38,60,28,52,20,62,30,54,22,3,35,11,43,1,33,9,41,51,19,59,27,49,17,57,25,15,47,7,39,13,45,5,37,63,31,55,23,61,29,53,21];
const KERNELS = {
  fs: [[1,0,7/16],[-1,1,3/16],[0,1,5/16],[1,1,1/16]],
  atk: [[1,0,1/8],[2,0,1/8],[-1,1,1/8],[0,1,1/8],[1,1,1/8],[0,2,1/8]]
};
function toBits(ink, w, h, mode) {
  const v = Float32Array.from(ink, t => t < .035 ? 0 : t > .97 ? 1 : t), k = KERNELS[mode];
  for (let y = 0; y < h; y++) {
    const back = k && (y & 1), dir = back ? -1 : 1; // alternate direction to avoid worm trails
    for (let n = 0; n < w; n++) {
      const x = back ? w - 1 - n : n, i = y * w + x, old = v[i];
      const on = mode === 'bayer' ? (old > (BAYER[(y & 7) * 8 + (x & 7)] + .5) / 64 ? 1 : 0) : (old >= .5 ? 1 : 0);
      v[i] = on;
      if (k) for (const [dx, dy, f] of k) {
        const X = x + dx * dir, Y = y + dy;
        if (X >= 0 && X < w && Y < h) v[Y * w + X] += (old - on) * f;
      }
    }
  }
  return v;
}

/* Glyph measuring: each character becomes a 4x8 map of where its ink sits. */
const CX = 4, CY = 8, SUB = CX * CY;
function measure(chars) {
  const c = document.createElement('canvas'), W = 32, H = 64; c.width = W; c.height = H;
  const g = c.getContext('2d', { willReadFrequently: true });
  g.font = '52px ' + MONO; const f = 52 * W / g.measureText('M').width;
  g.font = Math.min(f, 58) + 'px ' + MONO; g.textAlign = 'center'; g.textBaseline = 'alphabetic'; g.fillStyle = '#000';
  return chars.map(ch => {
    g.clearRect(0, 0, W, H); g.fillText(ch, W / 2, H * .74);
    const d = g.getImageData(0, 0, W, H).data, m = new Float32Array(SUB); let mean = 0;
    for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) m[(y >> 3) * CX + (x >> 3)] += d[(y * W + x) * 4 + 3] / 255 / 64;
    for (const q of m) mean += q / SUB;
    return { ch, m, mean };
  });
}
let asciiSet;
function getAscii() {
  if (asciiSet) return asciiSet;
  const chars = []; for (let i = 32; i < 127; i++) if (i !== 96) chars.push(String.fromCharCode(i));
  const set = measure(chars), top = Math.max(...set.map(s => s.mean));
  for (const s of set) { s.mean /= top; for (let i = 0; i < SUB; i++) s.m[i] = Math.min(1.15, s.m[i] / top * .8);
    const avg = s.m.reduce((a, b) => a + b) / SUB; s.rough = s.m.reduce((a, b) => a + (b - avg) ** 2, 0); }
  return asciiSet = set;
}
const BLOCKS = [[' ',()=>0],['░',()=>.25],['▒',()=>.5],['▓',()=>.75],['█',()=>1],
  ['▀',(x,y)=>+(y<CY/2)],['▄',(x,y)=>+(y>=CY/2)],['▌',(x)=>+(x<CX/2)],['▐',(x)=>+(x>=CX/2)]]
  .map(([ch, fn]) => { const m = new Float32Array(SUB); let mean = 0;
    for (let i = 0; i < SUB; i++) { m[i] = fn(i % CX, i / CX | 0); mean += m[i] / SUB; } return { ch, m, mean }; });

const splitChars = s => [...new Set(typeof Intl !== 'undefined' && Intl.Segmenter
  ? Array.from(new Intl.Segmenter().segment(s), q => q.segment) : Array.from(s))];
const rampCache = {};
function customRamp(s, noTick) {
  const key = s + noTick;
  if (rampCache[key]) return rampCache[key];
  const list = splitChars(s).filter(c => c.trim() && !(noTick && c === '`'));
  const set = measure(list.length ? list : ['#']).sort((a, b) => a.mean - b.mean).map(q => q.ch);
  return rampCache[key] = [' ', ...set];
}

function render(src, cols, o) {
  const rows = Math.max(1, Math.round(cols * src.h / src.w / o.ratio)), lines = [];
  if (o.style === 'braille') {
    const w = cols * 2, h = rows * 4, b = toBits(inkMap(src, w, h, o), w, h, src.isText ? 'none' : o.dither);
    for (let r = 0; r < rows; r++) {
      let s = '';
      for (let c = 0; c < cols; c++) {
        const i = r * 4 * w + c * 2;
        s += String.fromCharCode(0x2800 | b[i] | b[i+w] << 1 | b[i+2*w] << 2 | b[i+1] << 3 | b[i+w+1] << 4 | b[i+2*w+1] << 5 | b[i+3*w] << 6 | b[i+3*w+1] << 7);
      }
      lines.push(s);
    }
  } else {
    const shape = o.style === 'shape' || o.style === 'blocks';
    const kx = shape ? CX : 1, ky = shape ? CY : 1, w = cols * kx, ink = inkMap(src, w, rows * ky, o);
    const set = o.style === 'shape' ? getAscii() : BLOCKS;
    const ramp = o.style === 'ramp' ? [...RAMP70].reverse() : customRamp(o.custom, o.noTick);
    const err = new Float32Array((cols + 2) * (rows + 1)), t = new Float32Array(SUB), keep = o.dither === 'none' || src.isText ? 0 : shape ? .6 : .85;
    for (let r = 0; r < rows; r++) {
      let s = '';
      for (let c = 0; c < cols; c++) {
        const e = err[r * (cols + 2) + c + 1]; let left;
        if (shape) {
          let mean = 0;
          for (let y = 0; y < CY; y++) for (let x = 0; x < CX; x++) { const v = ink[(r * CY + y) * w + c * CX + x]; t[y * CX + x] = v + e; mean += v / SUB; }
          if (mean < .02) { s += ' '; continue; }
          let dev = 0; for (let i = 0; i < SUB; i++) dev += (t[i] - mean - e) ** 2;
          const flat = 1 - clamp(Math.sqrt(dev / SUB) * 5); // flat areas avoid | and _, which read as false edges
          mean += e;
          let best = null, bd = Infinity;
          for (const g of set) {
            const dm = mean - g.mean; let d = dm * dm * SUB * 2 + (g.rough || 0) * flat * 1.5;
            for (let i = 0; i < SUB && d < bd; i++) { const q = t[i] - g.m[i]; d += q * q; }
            if (d < bd) { bd = d; best = g; }
          }
          s += best.ch; left = mean - best.mean;
        } else {
          const v = ink[r * w + c];
          if (v < .02) { s += ' '; continue; }
          const k = Math.round(clamp(v + e) * (ramp.length - 1));
          s += ramp[k]; left = v + e - k / (ramp.length - 1);
        }
        left = Math.max(-.5, Math.min(.5, left)) * keep;
        const i = r * (cols + 2) + c + 1;
        err[i + 1] += left * 7 / 16; err[i + cols + 1] += left * 3 / 16; err[i + cols + 2] += left * 5 / 16; err[i + cols + 3] += left / 16;
      }
      lines.push(s);
    }
  }
  // Blank edges cost characters and show nothing, so drop them and spend the room on size.
  const blank = o.style === 'braille' ? /⠀+$/ : / +$/;
  const out = lines.map(l => l.replace(blank, ''));
  while (out.length > 1 && !out[0]) out.shift();
  while (out.length > 1 && !out[out.length - 1]) out.pop();
  return out.map(l => l || (o.style === 'braille' ? BLANK : ''));
}

/* ---------- Platforms ---------- */
const fence = L => '```\n' + L.join('\n') + '\n```';
const plain = L => L.join('\n');
const GSM = /^[\n\r @£$¥èéùìòÇØøÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ!"#¤%&'()*+,\-.\/0-9:;<=>?¡A-ZÄÖÑÜ§¿a-zäöñüà^{}\\[~\]|€]*$/;
const weightX = s => { let n = 0; for (const c of s) { const p = c.codePointAt(0); n += p <= 4351 || (p >= 8192 && p <= 8205) || (p >= 8208 && p <= 8223) || (p >= 8242 && p <= 8247) ? 1 : 2; } return n; };
const len = s => s.length;
// Braille usually falls back to a wider font than letters, so fewer fit on a line.
const safe = (p, o) => Math.round(p[o.screen] * (o.style === 'braille' ? .78 : 1));
// pc / phone: roughly how many characters fit on one line before the app wraps it.
const PLATFORMS = [
  { id:'discord', name:'Discord', sub:'2,000 characters', limit:2000, pc:112, phone:38, wrap:fence, code:true,
    dark:['#313338','#2b2d31','#dbdee1','#45474e'], light:['#ffffff','#f2f3f5','#2e3338','#d3d6db'], note:'Sent as a code block, so paste it exactly as copied.' },
  { id:'nitro', name:'Discord Nitro', sub:'4,000 characters', limit:4000, pc:112, phone:38, wrap:fence, code:true,
    dark:['#313338','#2b2d31','#dbdee1','#45474e'], light:['#ffffff','#f2f3f5','#2e3338','#d3d6db'], note:'Needs Nitro on the account that sends it. Sent as a code block, so paste it exactly as copied.' },
  { id:'whatsapp', name:'WhatsApp', sub:'Narrow bubbles', limit:65536, pc:62, phone:30, wrap:fence, code:true,
    dark:['#0b141a','#005c4b','#e9edef','#1f7a68'], light:['#efeae2','#d9fdd3','#111b21','#a9d6a1'], note:'Long messages fold behind "Read more". Bubble width sets the size here, not the character limit.' },
  { id:'telegram', name:'Telegram', sub:'4,096 characters', limit:4096, pc:56, phone:32, wrap:fence, code:true,
    dark:['#0e1621','#2b5278','#f5f5f5','#4a739b'], light:['#cfdfc5','#ffffff','#000000','#c5cfd8'], note:'Sent as a code block. Telegram hides the backticks once you send it.' },
  { id:'slack', name:'Slack', sub:'4,000 to be safe', limit:4000, pc:90, phone:36, wrap:fence, code:true,
    dark:['#1a1d21','#222529','#d1d2d3','#43474d'], light:['#ffffff','#f8f8f8','#1d1c1d','#d5d5d5'], note:'If Slack still shows the backticks after pasting, use its "Apply formatting" command.' },
  { id:'reddit', name:'Reddit comment', sub:'10,000 characters', limit:10000, pc:84, phone:40, wrap:L => L.map(l => '    ' + l).join('\n'), code:true,
    dark:['#0e1113','#181c1f','#d7dadc','#3a4247'], light:['#ffffff','#f6f8f9','#1c1c1c','#d3dade'], note:'Switch the comment box to the Markdown editor before pasting.' },
  { id:'instagram', name:'Instagram DM', sub:'1,000 characters', limit:1000, pc:34, phone:24, wrap:plain,
    dark:['#000000','#3797f0','#ffffff','#75b8f5'], light:['#ffffff','#efefef','#000000','#cccccc'], note:'Instagram has no code blocks. Braille stays lined up because every braille character is the same width.' },
  { id:'x', name:'X post', sub:'280, braille counts double', limit:280, pc:40, phone:26, wrap:plain, count:weightX,
    dark:['#000000','#16181c','#e7e9ea','#3a3e42'], light:['#ffffff','#f7f9f9','#0f1419','#cfd9de'], note:'X counts braille and block characters as two each, so a post holds about 130 of them.' },
  { id:'xp', name:'X Premium', sub:'25,000 characters', limit:25000, pc:40, phone:26, wrap:plain, count:weightX,
    dark:['#000000','#16181c','#e7e9ea','#3a3e42'], light:['#ffffff','#f7f9f9','#0f1419','#cfd9de'], note:'Long posts need a Premium account. The width of a post sets the size here.' },
  { id:'sms', name:'Text message', sub:'Up to 10 joined texts', limit:670, pc:24, phone:20, wrap:plain, sms:true,
    dark:['#000000','#2b6fe0','#ffffff','#6b9bec'], light:['#ffffff','#e5e5ea','#000000','#c2c2c8'], note:'Your carrier may charge for each joined text.' },
  { id:'plain', name:'Plain text', sub:'No limit', limit:Infinity, pc:180, phone:60, wrap:plain, code:true,
    dark:['#17181c','#202126','#ececec','#44464f'], light:['#ffffff','#f4f4f4','#111111','#cfcfcf'], note:'For files, READMEs and code comments. View it in a fixed-width font.' }
];
function cost(p, lines) {
  const s = p.wrap(lines);
  if (p.sms) { const g = GSM.test(s); return { n: s.length + (g ? (s.match(/[\^{}\\[~\]|€]/g) || []).length : 0), limit: g ? 1530 : 670 }; }
  return { n: (p.count || len)(s), limit: p.limit };
}
function fit(src, p, o) {
  const ok = w => { const L = render(src, w, o), c = cost(p, L); return c.n <= c.limit ? L : null; };
  let lo = 4, hi = safe(p, o), best = ok(hi);
  if (best) return { w: hi, lines: best };
  while (hi - lo > 1) { const m = lo + hi >> 1, L = ok(m); if (L) { lo = m; best = L; } else hi = m; }
  for (let w = lo + 1; w <= Math.min(lo + 3, safe(p, o)); w++) { const L = ok(w); if (L) { lo = w; best = L; } }
  return { w: lo, lines: best || render(src, lo, o) };
}

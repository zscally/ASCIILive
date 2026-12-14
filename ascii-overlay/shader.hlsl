// Pass 1 (Pick): one thread per character cell chooses the character.
// Pass 2 (Draw): paints each screen pixel from the chosen character.
cbuffer C : register(b0) {
  float2 origin, srcSize;          // where the overlay sits on the monitor, and the monitor size
  float2 cell; int2 grid;          // character size in pixels, and how many there are
  int style, colour, lit, count;   // style: 0 braille, 1 shaped, 2 shaded, 3 blocks, 4 own
  float bright, contrast, localC, sharp;
  float edges, clarity; int dither; float see;
  float2 lens; float lensR, pad;   // clear spot around the pointer
};
static const int BAYER[64] = {0,32,8,40,2,34,10,42,48,16,56,24,50,18,58,26,12,44,4,36,14,46,6,38,60,28,52,20,62,30,54,22,3,35,11,43,1,33,9,41,51,19,59,27,49,17,57,25,15,47,7,39,13,45,5,37,63,31,55,23,61,29,53,21};
static const uint BIT[8] = {0, 3, 1, 4, 2, 5, 6, 7};   // braille dot order, row by row

Texture2D<float4> Src : register(t0);
StructuredBuffer<float> Feat : register(t1);   // per character: 32 ink samples, average, roughness
SamplerState Smp : register(s0);
RWTexture2D<uint> Idx : register(u0);
RWTexture2D<unorm float4> Col : register(u1);   // ink colour
RWTexture2D<unorm float4> Bak : register(u2);   // colour behind it

float lum(float2 uv, float lod) {
  float3 c = Src.SampleLevel(Smp, uv, lod).rgb; float l = dot(c, float3(.299, .587, .114));
  return colour == 0 ? lerp(l, max(c.r, max(c.g, c.b)), .4) : l;   // in colour, strong reds and blues should not vanish
}

float inkAt(float2 uv, float lod, float2 st) {
  float l = lum(uv, lod), v = l;
  if (localC > 0) {
    float2 o = 64 / srcSize;
    float around = (lum(uv + o, 6) + lum(uv - o, 6) + lum(uv + float2(o.x, -o.y), 6) + lum(uv + float2(-o.x, o.y), 6)) * .25;
    v += localC * 1.4 * (l - around);
  }
  if (sharp > 0) v += sharp * 2.5 * (l - lum(uv, lod + 1.6));
  v = saturate((v - .5) * exp2(contrast * 1.6) + .5 + bright * .5);
  float ink = pow(abs(lit ? v : 1 - v), 1.25);
  if (edges > 0) {
    float gx = lum(uv + float2(st.x, 0), lod) - lum(uv - float2(st.x, 0), lod);
    float gy = lum(uv + float2(0, st.y), lod) - lum(uv - float2(0, st.y), lod);
    ink = lerp(ink, saturate(length(float2(gx, gy)) * 3 - .1), edges);
  }
  return ink;
}
float threshold(int2 p) {
  if (dither == 1) return (BAYER[(p.y & 7) * 8 + (p.x & 7)] + .5) / 64;
  if (dither == 0) return frac(52.9829189 * frac(dot(float2(p), float2(.06711056, .00583715)))) * .96 + .02;
  return .5;
}

float bright3(float3 c) { float l = dot(c, float3(.299, .587, .114)); return colour == 0 ? lerp(l, max(c.r, max(c.g, c.b)), .4) : l; }

// Two colours per character. Where the cell holds an edge (text, icons, window borders) they are the two sides of
// that edge; where it is flat they are a lighter and darker shade of the same colour, so the character still shows.
// The fourth value marks cells crossed by text-like contrast: Draw traces the true stroke there.
void paint(uint2 id, float3 c, float3 hi, float nh, float3 lo, float nl, float edge, float range) {
  float m = max(max(c.r, c.g), max(c.b, .02));
  float3 ink = lerp(c, c / m, .7), back = c * .15;
  float3 flatInk = saturate(c * 1.25 + .05), flatBack = c * .8;
  float3 eInk = nh > .01 ? hi / nh : flatInk, eBack = nl > .01 ? lo / nl : flatBack;
  Col[id] = float4(lerp(ink, lerp(flatInk, eInk, edge), clarity), clarity * smoothstep(.12, .35, range));
  Bak[id] = float4(lerp(back, lerp(flatBack, eBack, edge), clarity), 1);
}

[numthreads(8, 8, 1)]
void Pick(uint3 id : SV_DispatchThreadID) {
  if (any(int2(id.xy) >= grid)) return;
  float2 base = origin + id.xy * cell;
  float3 c = Src.SampleLevel(Smp, (base + cell * .5) / srcSize, log2(cell.x)).rgb;
  float3 hi = 0, lo = 0; float nh = 0, nl = 0, mn = 1, mx = 0, edge = 0;
  uint best = 0; int i, k, g;
  if (style == 0) {
    float2 d = cell / float2(2, 4); float lod = max(0, log2(d.x));
    float3 cs[8]; float ls[8];
    for (i = 0; i < 8; i++) { cs[i] = Src.SampleLevel(Smp, (base + (float2(i & 1, i >> 1) + .5) * d) / srcSize, lod).rgb; ls[i] = bright3(cs[i]); mn = min(mn, ls[i]); mx = max(mx, ls[i]); }
    edge = clarity * saturate((mx - mn - .03) * 9);
    for (i = 0; i < 8; i++) {
      int2 p = int2(i & 1, i >> 1);
      float ink = inkAt((base + (p + .5) * d) / srcSize, lod, d / srcSize);
      float byShade = ink > .03 ? ink - threshold(int2(id.xy) * int2(2, 4) + p) : -1;
      float byEdge = (ls[i] - (mn + mx) * .5) / max(mx - mn, .01) * (lit ? 2 : -2);
      if (lerp(byShade, byEdge, edge) >= 0) { best |= 1u << BIT[i]; hi += cs[i]; nh++; } else { lo += cs[i]; nl++; }
    }
  } else if (style == 1 || style == 3) {
    float t[32], ls[32]; float3 cs[32]; float mean = 0, dev = 0;
    float2 d = cell / float2(4, 8); float lod = max(0, log2(d.x));
    for (i = 0; i < 32; i++) { cs[i] = Src.SampleLevel(Smp, (base + (float2(i & 3, i >> 2) + .5) * d) / srcSize, lod).rgb; ls[i] = bright3(cs[i]); mn = min(mn, ls[i]); mx = max(mx, ls[i]); }
    edge = clarity * saturate((mx - mn - .05) * 7);
    for (i = 0; i < 32; i++) {
      float n = (ls[i] - mn) / max(mx - mn, .01); if (!lit) n = 1 - n;
      hi += cs[i] * n; nh += n; lo += cs[i] * (1 - n); nl += 1 - n;
      t[i] = lerp(inkAt((base + (float2(i & 3, i >> 2) + .5) * d) / srcSize, lod, d / srcSize), n, edge); mean += t[i] / 32;
    }
    if (mean > .02) {
      for (i = 0; i < 32; i++) dev += (t[i] - mean) * (t[i] - mean);
      float flatness = 1 - saturate(sqrt(dev / 32) * 5), want = mean;
      if (dither != 2) want += (threshold(id.xy) - .5) * .12 * flatness;   // breaks up banding in flat areas
      float bd = 1e9;
      [loop] for (g = 0; g < count; g++) {
        int o = g * 34; float dm = want - Feat[o + 32], e = dm * dm * 64 + Feat[o + 33] * flatness * 1.5;
        [unroll] for (k = 0; k < 32; k++) { float q = t[k] - Feat[o + k]; e += q * q; }
        if (e < bd) { bd = e; best = g; }
      }
    }
  } else {
    for (i = 0; i < 32; i++) { float l = bright3(Src.SampleLevel(Smp, (base + (float2(i & 3, i >> 2) + .5) * cell / float2(4, 8)) / srcSize, max(0, log2(cell.x / 4))).rgb); mn = min(mn, l); mx = max(mx, l); }
    float ink = inkAt((base + cell * .5) / srcSize, log2(cell.x), cell / srcSize);
    float n = count - 1, jitter = dither == 2 ? 0 : (threshold(id.xy) - .5) * .9;
    best = ink < .02 ? 0 : (uint)clamp(round(ink * n + jitter), 0, n);
  }
  Idx[id.xy] = best;
  paint(id.xy, c, hi, nh, lo, nl, edge, mx - mn);
}

Texture2D<uint> IdxR : register(t0);
Texture2D<float4> ColR : register(t1);
Texture2D<float> Atlas : register(t2);
Texture2D<float4> BakR : register(t3);
Texture2D<float4> Real : register(t4);

float4 Full(uint v : SV_VertexID) : SV_Position { return float4(v == 1 ? 3 : -1, v == 2 ? -3 : 1, 0, 1); }

float4 Draw(float4 pos : SV_Position) : SV_Target {
  int2 p = int2(pos.xy), cs = int2(cell), id = p / cs, q = p - id * cs;
  uint g = IdxR.Load(int3(id, 0)); float4 ct = ColR.Load(int3(id, 0)); float3 c = ct.rgb; float a;
  if (style == 0) {
    float d = cell.x * .5; int2 k = min(int2(q / d), int2(1, 3));
    float on = (g >> BIT[k.y * 2 + k.x]) & 1;
    a = d <= 2 ? on : on * saturate(d * .45 - length(q + .5 - (k + .5) * d) + .5);
  } else a = Atlas.Load(int3(g * cs.x + q.x, q.y, 0));
  float3 paper, ink;
  if (colour == 0) {          // the screen's own colours
    ink = c; paper = BakR.Load(int3(id, 0)).rgb;
  }
  else if (colour == 1) { ink = .93; paper = float3(.02, .02, .025); }
  else if (colour == 2) { ink = float3(.25, 1, .45); paper = float3(0, .035, .012); }
  else { ink = float3(.114, .165, .47); paper = float3(.97, .9, .545); }
  float real = see; if (lensR > 0) real = max(real, 1 - smoothstep(lensR - 14, lensR, length(pos.xy - lens)));
  float3 o = lerp(paper, ink, a), px = Real.Load(int3(p + int2(origin), 0)).rgb;
  if (colour > 0) { float l = smoothstep(.1, .7, dot(px, float3(.299, .587, .114))); o = lerp(o, lerp(paper, ink, lit ? l : 1 - l), ct.a); } else o = lerp(o, px, ct.a);
  return float4(lerp(o, px, real), 1);
}

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

/// Characters drawn at the exact on-screen size, plus a 4x8 map of where each one's ink sits.
sealed class Glyphs {
  public byte[] Atlas; public float[] Feat; public int Count, CellW, CellH;
  const string Ramp70 = "$@B%8&WM#*oahkbdpqwmZO0QLCJUYXzcvunxrjft/\\|()1{}[]?-_+=~<>i!lI;:,\"^'. ";

  static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, string), Glyphs> cache = new();
  static (int, int, string) Key(Settings s) => (s.Style, s.Size, s.Style == 4 ? s.Custom : "");
  public static bool Ready(Settings s) => cache.ContainsKey(Key(s));
  public static Glyphs Get(Settings s) { if (cache.Count > 200) cache.Clear(); return cache.GetOrAdd(Key(s), k => Build(k.Item1, k.Item2, k.Item3)); }

  static Glyphs Build(int style, int cw, string custom) {
    int ch = cw * 2;
    if (style == 3) return Blocks(cw, ch);
    string[] set = style switch {
      1 => Enumerable.Range(32, 95).Select(i => ((char)i).ToString()).ToArray(),
      2 => Ramp70.Reverse().Select(c => c.ToString()).ToArray(),
      4 => Split(custom),
      _ => new[] { " " }
    };
    const int W = 32, H = 64;
    var fine = set.Select(s => Draw(s, W, H)).ToArray();
    var means = fine.Select(b => b.Average(v => v / 255f)).ToArray();
    if (style == 4) {
      var order = Enumerable.Range(0, set.Length).OrderBy(i => means[i]).ToArray();
      set = order.Select(i => set[i]).ToArray(); fine = order.Select(i => fine[i]).ToArray(); means = order.Select(i => means[i]).ToArray();
    }
    float top = Math.Max(means.Max(), .001f);
    var g = New(set.Length, cw, ch);
    for (int n = 0; n < set.Length; n++) {
      var m = new float[32];
      for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) m[(y >> 3) * 4 + (x >> 3)] += fine[n][y * W + x] / 255f / 64;
      for (int i = 0; i < 32; i++) m[i] = Math.Min(1.15f, m[i] / top * .8f);
      g.Put(n, m, means[n] / top);
      var px = Draw(set[n], cw, ch);
      for (int y = 0; y < ch; y++) Array.Copy(px, y * cw, g.Atlas, y * cw * g.Count + n * cw, cw);
    }
    return g;
  }
  static Glyphs New(int n, int cw, int ch) => new() { Count = n, CellW = cw, CellH = ch, Atlas = new byte[n * cw * ch], Feat = new float[n * 34] };
  void Put(int n, float[] m, float mean) {
    float avg = m.Average();
    Array.Copy(m, 0, Feat, n * 34, 32); Feat[n * 34 + 32] = mean; Feat[n * 34 + 33] = m.Sum(v => (v - avg) * (v - avg));
  }
  static string[] Split(string s) {
    var l = new List<string> { " " }; var e = StringInfo.GetTextElementEnumerator(s ?? "");
    while (e.MoveNext() && l.Count < 120) { var t = e.GetTextElement(); if (t.Trim() != "" && !l.Contains(t)) l.Add(t); }
    if (l.Count == 1) l.Add("#");
    return l.ToArray();
  }
  static Glyphs Blocks(int cw, int ch) {
    var f = new Func<float, float, float>[] { (x, y) => 0, (x, y) => .25f, (x, y) => .5f, (x, y) => .75f, (x, y) => 1,
      (x, y) => y < .5f ? 1 : 0, (x, y) => y >= .5f ? 1 : 0, (x, y) => x < .5f ? 1 : 0, (x, y) => x >= .5f ? 1 : 0 };
    var g = New(f.Length, cw, ch);
    for (int n = 0; n < f.Length; n++) {
      var m = new float[32]; for (int i = 0; i < 32; i++) m[i] = f[n]((i % 4 + .5f) / 4, (i / 4 + .5f) / 8);
      g.Put(n, m, m.Average()); g.Feat[n * 34 + 33] = 0;
      for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++) g.Atlas[y * cw * g.Count + n * cw + x] = (byte)(255 * f[n]((x + .5f) / cw, (y + .5f) / ch));
    }
    return g;
  }
  static unsafe byte[] Draw(string s, int w, int h) {
    using var b = new Bitmap(w, h, PixelFormat.Format32bppArgb); using var g = Graphics.FromImage(b);
    g.Clear(Color.Black); g.TextRenderingHint = TextRenderingHint.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    using var font = new Font("Consolas", w / .55f, w < 9 ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces };
    g.DrawString(s, font, Brushes.White, new RectangleF(-w, -h * .25f, w * 3, h * 1.5f), fmt);
    var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, b.PixelFormat); var o = new byte[w * h];
    for (int y = 0; y < h; y++) { var p = (byte*)d.Scan0 + y * d.Stride; for (int x = 0; x < w; x++) o[y * w + x] = p[x * 4 + 1]; }
    b.UnlockBits(d); return o;
  }
}

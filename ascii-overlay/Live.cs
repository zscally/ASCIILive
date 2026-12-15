using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Color = System.Drawing.Color;

sealed record Settings {
  public int Style { get; init; } public int Size { get; init; } = 6; public int Colour { get; init; } public int Dither { get; init; }
  public float Clarity { get; init; } = 1; public float See { get; init; } public int Lens { get; init; } public float Bright { get; init; } public float Contrast { get; init; } = .15f; public float Local { get; init; } = .45f;
  public float Sharp { get; init; } = .4f; public float Edges { get; init; } public bool Invert { get; init; } public string Custom { get; init; } = "@#*+-.";
  /// Braille needs two whole pixels per column pair; letters need at least three to have any shape.
  public Settings Fit() => this with { Size = Style == 0 ? Math.Clamp(Size, 2, 40) / 2 * 2 : Math.Clamp(Size, 3, 40) };
  public bool Instant { get; init; } = true;
}

[StructLayout(LayoutKind.Sequential)]
struct Consts {
  public float Ox, Oy, Sw, Sh, Cw, Ch; public int Gx, Gy, Style, Colour, Lit, Count;
  public float Bright, Contrast, Local, Sharp, Edges, Clarity; public int Dither; public float See, Lx, Ly, Lr, Pad;
}

/// Everything that happens on the graphics card. Used by the live overlay and by still renders.
sealed class Pipeline : IDisposable {
  public readonly ID3D11Device Dev; public readonly ID3D11DeviceContext Ctx;
  readonly ID3D11ComputeShader pick; readonly ID3D11VertexShader vs; readonly ID3D11PixelShader ps; readonly ID3D11SamplerState smp; readonly ID3D11Buffer cb;
  ID3D11Texture2D src, idx, col, bak, atlas; ID3D11ShaderResourceView srcV, idxV, colV, bakV, atlasV, featV; ID3D11UnorderedAccessView idxU, colU, bakU; ID3D11Buffer feat;
  (int, int, string) glyphKey = (-1, 0, ""); (int, int) gridKey; int count = 1, srcW, srcH;

  public Pipeline(ID3D11Device dev) {
    Dev = dev; Ctx = dev.ImmediateContext;
    string code; using (var r = new StreamReader(typeof(Pipeline).Assembly.GetManifestResourceStream("shader.hlsl"))) code = r.ReadToEnd();
    byte[] C(string entry, string profile) {
      var hr = Compiler.Compile(code, entry, "shader.hlsl", profile, out Blob blob, out Blob err);
      if (hr.Failure) throw new Exception(err?.AsString() ?? hr.ToString());
      return blob.AsBytes();
    }
    pick = dev.CreateComputeShader(C("Pick", "cs_5_0")); vs = dev.CreateVertexShader(C("Full", "vs_5_0")); ps = dev.CreatePixelShader(C("Draw", "ps_5_0"));
    smp = dev.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp, 0, 1, ComparisonFunction.Never, 0, float.MaxValue));
    cb = dev.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Consts>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
  }
  ID3D11Texture2D Tex(int w, int h, Format f, BindFlags bind, uint mips = 1, ResourceOptionFlags misc = 0) => Dev.CreateTexture2D(new Texture2DDescription {
    Width = (uint)w, Height = (uint)h, MipLevels = mips, ArraySize = 1, Format = f, SampleDescription = new SampleDescription(1, 0), BindFlags = bind, MiscFlags = misc });
  public void SetSourceSize(int w, int h) {
    if (w == srcW && h == srcH) return;
    srcW = w; srcH = h; srcV?.Dispose(); src?.Dispose();
    src = Tex(w, h, Format.B8G8R8A8_UNorm, BindFlags.ShaderResource | BindFlags.RenderTarget, 0, ResourceOptionFlags.GenerateMips);
    srcV = Dev.CreateShaderResourceView(src);
  }
  public void Copy(ID3D11Texture2D frame) => Ctx.CopySubresourceRegion(src, 0, 0, 0, 0, frame, 0);
  public void Shrink() => Ctx.GenerateMips(srcV);
  public void Load(Bitmap b) {
    SetSourceSize(b.Width, b.Height);
    var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    Ctx.UpdateSubresource(src, 0, null, d.Scan0, (uint)d.Stride, 0); b.UnlockBits(d); Ctx.GenerateMips(srcV);
  }
  unsafe void Prepare(Settings s, int gx, int gy) {
    var key = (s.Style, s.Size, s.Style == 4 ? s.Custom : "");
    if (key != glyphKey) {
      glyphKey = key; var g = Glyphs.Get(s); count = g.Count;
      foreach (var x in new IDisposable[] { atlasV, atlas, featV, feat }) x?.Dispose();
      int aw = g.Count * g.CellW;
      atlas = Tex(aw, g.CellH, Format.R8_UNorm, BindFlags.ShaderResource);
      fixed (byte* p = g.Atlas) Ctx.UpdateSubresource(atlas, 0, null, (IntPtr)p, (uint)aw, 0);
      atlasV = Dev.CreateShaderResourceView(atlas);
      feat = Dev.CreateBuffer(new BufferDescription { ByteWidth = (uint)g.Feat.Length * 4, BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Default, MiscFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
      fixed (float* p = g.Feat) Ctx.UpdateSubresource(feat, 0, null, (IntPtr)p, 0, 0);
      featV = Dev.CreateShaderResourceView(feat);
    }
    if (gridKey != (gx, gy)) {
      gridKey = (gx, gy); foreach (var x in new IDisposable[] { idxV, idxU, idx, colV, colU, col, bakV, bakU, bak }) x?.Dispose();
      bak = Tex(gx, gy, Format.R8G8B8A8_UNorm, BindFlags.ShaderResource | BindFlags.UnorderedAccess); bakV = Dev.CreateShaderResourceView(bak); bakU = Dev.CreateUnorderedAccessView(bak);
      idx = Tex(gx, gy, Format.R32_UInt, BindFlags.ShaderResource | BindFlags.UnorderedAccess); col = Tex(gx, gy, Format.R8G8B8A8_UNorm, BindFlags.ShaderResource | BindFlags.UnorderedAccess);
      idxV = Dev.CreateShaderResourceView(idx); idxU = Dev.CreateUnorderedAccessView(idx); colV = Dev.CreateShaderResourceView(col); colU = Dev.CreateUnorderedAccessView(col);
    }
  }
  public unsafe void Render(Settings s, ID3D11RenderTargetView target, int w, int h, int ox, int oy, Point lens = default) {
    int cw = s.Size, ch = cw * 2, gx = (w + cw - 1) / cw, gy = (h + ch - 1) / ch;
    Prepare(s, gx, gy);
    bool darkPaper = s.Colour < 3;
    var c = new Consts { Ox = ox, Oy = oy, Sw = srcW, Sh = srcH, Cw = cw, Ch = ch, Gx = gx, Gy = gy, Style = s.Style, Colour = s.Colour, Lit = darkPaper != s.Invert ? 1 : 0, Count = count,
      Bright = s.Bright, Contrast = s.Contrast, Local = s.Local, Sharp = s.Sharp, Edges = s.Edges, Clarity = s.Clarity, Dither = s.Dither, See = s.See, Lx = lens.X, Ly = lens.Y, Lr = s.Lens };
    Ctx.UpdateSubresource(cb, 0, null, (IntPtr)(&c), 0, 0);
    Ctx.CSSetShader(pick); Ctx.CSSetConstantBuffer(0, cb); Ctx.CSSetSampler(0, smp); Ctx.CSSetShaderResource(0, srcV); Ctx.CSSetShaderResource(1, featV);
    Ctx.CSSetUnorderedAccessView(0, idxU); Ctx.CSSetUnorderedAccessView(1, colU); Ctx.CSSetUnorderedAccessView(2, bakU);
    Ctx.Dispatch((uint)(gx + 7) / 8, (uint)(gy + 7) / 8, 1);
    Ctx.CSSetUnorderedAccessView(0, null); Ctx.CSSetUnorderedAccessView(1, null); Ctx.CSSetUnorderedAccessView(2, null); Ctx.CSSetShaderResource(0, null);
    Ctx.OMSetRenderTargets(target); Ctx.RSSetViewport(new Viewport(0, 0, w, h)); Ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
    Ctx.VSSetShader(vs); Ctx.PSSetShader(ps); Ctx.PSSetConstantBuffer(0, cb);
    Ctx.PSSetShaderResource(0, idxV); Ctx.PSSetShaderResource(1, colV); Ctx.PSSetShaderResource(2, atlasV); Ctx.PSSetShaderResource(3, bakV); Ctx.PSSetShaderResource(4, srcV);
    Ctx.Draw(3, 0);
    foreach (uint i in new uint[] { 0, 1, 3, 4 }) Ctx.PSSetShaderResource(i, null);
  }
  public unsafe Bitmap Read(ID3D11Texture2D t, int w, int h) {
    using var st = Dev.CreateTexture2D(new Texture2DDescription { Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read });
    Ctx.CopyResource(st, t); var m = Ctx.Map(st, 0, MapMode.Read);
    var b = new Bitmap(w, h, PixelFormat.Format32bppRgb); var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat);
    for (int y = 0; y < h; y++) Buffer.MemoryCopy((byte*)m.DataPointer + y * (long)m.RowPitch, (byte*)d.Scan0 + y * (long)d.Stride, w * 4, w * 4);
    b.UnlockBits(d); Ctx.Unmap(st, 0); return b;
  }
  public static Bitmap Still(Bitmap img, Settings s) {
    D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null, out ID3D11Device dev).CheckError();
    using (dev) using (var p = new Pipeline(dev)) {
      using var b = img.Clone(new Rectangle(0, 0, img.Width, img.Height), PixelFormat.Format32bppArgb); p.Load(b);
      using var t = p.Tex(b.Width, b.Height, Format.B8G8R8A8_UNorm, BindFlags.RenderTarget);
      using var v = dev.CreateRenderTargetView(t); p.Render(s, v, b.Width, b.Height, 0, 0, new Point(b.Width / 4, b.Height / 4)); return p.Read(t, b.Width, b.Height);
    }
  }
  public void Dispose() { foreach (var x in new IDisposable[] { srcV, src, idxV, idxU, idx, colV, colU, col, bakV, bakU, bak, atlasV, atlas, featV, feat, pick, vs, ps, smp, cb, Ctx }) x?.Dispose(); }
}

/// Copies each new desktop frame, redraws it as characters, shows it. Sleeps while nothing on screen changes.
sealed class Live {
  readonly IntPtr hwnd; readonly Rectangle area; readonly Thread thread; volatile bool stop, dirty = true; volatile Settings settings; volatile Action<Bitmap> want;
  long frames; double gpuMs, lagMs, waitMs; public double WaitMs => waitMs; long missed; public long Missed => Interlocked.Read(ref missed); public System.Collections.Concurrent.ConcurrentQueue<long> Times; public string LastChange = "";
  public (long frames, double gpu, double lag) Stats => (Interlocked.Read(ref frames), gpuMs, lagMs);

  public Live(IntPtr hwnd, Rectangle area, Settings s, Action<string> failed) {
    this.hwnd = hwnd; this.area = area; settings = s;
    thread = new Thread(() => { timeBeginPeriod(1); try { Run(); } catch (Exception e) { if (!stop) failed(e.Message); } finally { timeEndPeriod(1); } }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Live ASCII" };
    thread.Start();
  }
  volatile Settings latest;
  public void Set(Settings s) {
    latest = s;
    if (Glyphs.Ready(s)) { settings = s; dirty = true; }
    else Task.Run(() => { Glyphs.Get(s); if (latest == s) { settings = s; dirty = true; } });
  }
  [DllImport("gdi32.dll")] static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);
  [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
  [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
  [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
  /// Ask Windows to serve this small job ahead of games. Each request is optional; refusal is fine.
  static void Prioritise(ID3D11Device dev) {
    uint i = 0; AvSetMmThreadCharacteristicsW("Capture", ref i);
    D3DKMTSetProcessSchedulingPriorityClass(Process.GetCurrentProcess().Handle, 4);
    using var d = dev.QueryInterface<IDXGIDevice1>(); try { d.GPUThreadPriority = 7; } catch (SharpGenException) { }
    d.MaximumFrameLatency = 3; // never wait in line; see Present
  }
  // Freezing holds the last desktop frame. `held` runs once the loop has let go of the screen, when it is safe to become visible to capture.
  volatile int hold; volatile Action held; int holds;
  public bool Frozen => hold != 0;
  public void Freeze(Action ready) { held = ready; hold = ++holds; }
  public void Thaw() { hold = 0; }
  public void Grab(Action<Bitmap> done) { want = done; dirty = true; }
  /// A normal window that gets a copy of every frame, for Discord, Zoom or OBS to capture. Zero for none.
  public IntPtr Share { get => share; set { share = value; dirty = true; } }
  volatile nint share;
  public void Stop() { stop = true; thread.Join(1500); }

  /// Did anything change inside our area? Skipping the rest of the screen saves work.
  bool Touches(IDXGIOutputDuplication dup, OutduplFrameInfo info, Rectangle mon) {
    if (info.TotalMetadataBufferSize == 0) return true;
    var rects = new Vortice.RawRect[info.TotalMetadataBufferSize / 16 + 1]; uint size = (uint)rects.Length * 16;
    if (dup.GetFrameMoveRects(0, null, out uint moves).Failure && moves > 0) return true;
    if (dup.GetFrameDirtyRects(size, rects, out uint used).Failure) return true;
    for (int i = 0; i < used / 16; i++) {
      var q = Rectangle.FromLTRB(rects[i].Left + mon.X, rects[i].Top + mon.Y, rects[i].Right + mon.X, rects[i].Bottom + mon.Y);
      if (q.IntersectsWith(area)) { LastChange = q.ToString(); return true; }
    }
    return false;
  }

  /// Time from Windows drawing something to our version of it reaching the monitor.
  double showMs, depth; long drained; public double ShowMs => showMs; readonly long[] stamps = new long[64];
  void Track(IDXGISwapChain1 chain, long source) {
    stamps[chain.LastPresentCount & 63] = source;
    if (chain.GetFrameStatistics(out var f).Failure || f.SyncQPCTime == 0) return;
    depth += (chain.LastPresentCount - f.PresentCount - depth) * .1;
    long t = stamps[f.PresentCount & 63]; if (t == 0) return; stamps[f.PresentCount & 63] = 0;
    double ms = (f.SyncQPCTime - t) * 1000.0 / Stopwatch.Frequency; if (ms > -50 && ms < 500) showMs += (ms - showMs) * .05;
  }

  long content; public long Content => Interlocked.Read(ref content);
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct DevMode {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public ushort Spec, Driver, Size, Extra; public uint Fields; public int X, Y; public uint Orientation, FixedOutput; public short Colour, Duplex, YRes, TT, Collate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form; public ushort LogPixels; public uint Bits, Width, Height, Flags, Frequency; public uint A, B, C, D, E, F, G, H;
  }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int mode, ref DevMode m);
  static double Refresh(Rectangle r) {
    var m = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
    return EnumDisplaySettingsW(Screen.FromRectangle(r).DeviceName, -1, ref m) && m.Frequency > 20 ? m.Frequency + .9 : 60; // Windows rounds down, e.g. 143.9 to 143
  }

  /// Frames can pile up in line, and each one waiting adds a refresh of delay. Let the line empty when that happens.
  void Drain(IDXGISwapChain1 chain, long now) {
    if (depth < 1.5 || now - drained < Stopwatch.Frequency / 3) return;
    drained = now; depth = 0;
    for (int i = 0; i < 40 && chain.GetFrameStatistics(out var f).Success && f.PresentCount < chain.LastPresentCount; i++) Thread.Sleep(1);
  }

  // The share window's own swap chain. Windows stretches its fixed-size picture to fit the window.
  // It uses the older copy model on purpose: the picture lands in the window itself, so apps that read windows the old way
  // (Discord's window capture can) see every frame. With the newer flip model they only ever got the first one.
  IDXGISwapChain1 mirror; ID3D11Texture2D mirrorBuf; nint mirrorFor;
  void DropMirror() { mirrorBuf?.Dispose(); mirror?.Dispose(); mirrorBuf = null; mirror = null; mirrorFor = 0; }
  /// Copies the finished frame before Present, while the back buffer still holds it.
  void Mirror(ID3D11Device dev, IDXGIFactory2 factory, ID3D11Texture2D back, int w, int h) {
    nint want = share;
    if (want != mirrorFor) {
      DropMirror();
      if (want != 0) try {
        mirror = factory.CreateSwapChainForHwnd(dev, want, new SwapChainDescription1 { Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), BufferUsage = Usage.RenderTargetOutput, BufferCount = 1, SwapEffect = SwapEffect.Discard, Scaling = Scaling.Stretch, AlphaMode = Vortice.DXGI.AlphaMode.Ignore });
        factory.MakeWindowAssociation(want, WindowAssociationFlags.IgnoreAll);
        mirrorBuf = mirror.GetBuffer<ID3D11Texture2D>(0); mirrorFor = want;
      } catch (SharpGenException) { DropMirror(); share = 0; return; }
    }
    if (mirror != null) dev.ImmediateContext.CopyResource(mirrorBuf, back);
  }
  void ShowMirror() {
    if (mirror == null) return;
    var hr = mirror.Present(0, PresentFlags.None); // hidden or minimised windows report "occluded", which is fine
    if (hr.Failure) { DropMirror(); share = 0; }
  }

  void Run() {
    using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
    IDXGIAdapter1 adapter = null; IDXGIOutput1 output = null; var mon = Rectangle.Empty; var centre = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
    for (uint a = 0; output == null && factory.EnumAdapters1(a, out var ad).Success; a++) {
      for (uint o = 0; output == null && ad.EnumOutputs(o, out var op).Success; o++) using (op) {
        var r = op.Description.DesktopCoordinates; var rc = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (rc.Contains(centre)) { adapter = ad; output = op.QueryInterface<IDXGIOutput1>(); mon = rc; }
      }
      if (output == null) ad.Dispose();
    }
    if (output == null) throw new Exception("Could not find that monitor.");
    D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null, out ID3D11Device dev).CheckError();
    using (adapter) using (output) using (dev) using (var pipe = new Pipeline(dev)) {
      Prioritise(dev); double period = Stopwatch.Frequency / Refresh(area); long due = 0, moved = 0; content = 0;
      int w = area.Width, h = area.Height; bool tear = false;
      try { using var f5 = factory.QueryInterface<IDXGIFactory5>(); tear = settings.Instant && f5.PresentAllowTearing; } catch (SharpGenException) { }
      using var chain = factory.CreateSwapChainForHwnd(dev, hwnd, new SwapChainDescription1 { Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), BufferUsage = Usage.RenderTargetOutput, BufferCount = 3, SwapEffect = SwapEffect.FlipDiscard, Scaling = Scaling.None, AlphaMode = Vortice.DXGI.AlphaMode.Ignore, Flags = tear ? SwapChainFlags.AllowTearing : SwapChainFlags.None });
      using var back = chain.GetBuffer<ID3D11Texture2D>(0); using var rtv = dev.CreateRenderTargetView(back);
      using var t0 = dev.CreateQuery(new QueryDescription(QueryType.Timestamp)); using var t1 = dev.CreateQuery(new QueryDescription(QueryType.Timestamp)); using var dj = dev.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
      IDXGIOutputDuplication dup = null; bool have = false, timing = false; int tries = 0, holding = 0; var pointer = Point.Empty;
      try {
        while (!stop) {
          int wanted = hold;
          if (wanted != 0 && have) {
            if (holding != wanted) { if (holding == 0) pointer = Cursor.Position; holding = wanted; dup?.Dispose(); dup = null; held?.Invoke(); }
            if (!dirty) { Thread.Sleep(8); continue; }
            dirty = false; pipe.Render(settings, rtv, w, h, area.X - mon.X, area.Y - mon.Y, new Point(pointer.X - area.X, pointer.Y - area.Y));
            var still = want; if (still != null) { want = null; still(pipe.Read(back, w, h)); }
            Mirror(dev, factory, back, w, h); chain.Present(0, tear ? PresentFlags.AllowTearing : PresentFlags.Restart).CheckError(); ShowMirror(); continue;
          }
          // Give Windows time to hide us from capture again, so the first new frame is the real desktop.
          if (holding != 0) { holding = 0; have = false; Thread.Sleep(120); }
          if (dup == null) {
            // Sign-in prompts and display changes take the screen away for a moment; keep asking.
            try { dup = output.DuplicateOutput(dev); tries = 0; }
            catch (SharpGenException e) { if (++tries > 100) throw new Exception("Windows would not share the screen: " + e.Message); Thread.Sleep(100); continue; }
          }
          // While things move, wake at every refresh. Two seconds after the last change, rest.
          long now = Stopwatch.GetTimestamp(); bool active = now - moved < 2 * Stopwatch.Frequency;
          uint wait = !have ? 200u : active ? (uint)Math.Max(0, (due - now) * 1000 / Stopwatch.Frequency) : 30u;
          Drain(chain, now);
          var hr = dup.AcquireNextFrame(wait, out var info, out var res); bool fresh = false, timed = false;
          if (hr.Success) {
            if (have && info.AccumulatedFrames > 1) Interlocked.Add(ref missed, info.AccumulatedFrames - 1);
            fresh = !have || (info.LastPresentTime != 0 && Touches(dup, info, mon)); if (fresh && info.LastPresentTime != 0) waitMs += ((Stopwatch.GetTimestamp() - info.LastPresentTime) * 1000.0 / Stopwatch.Frequency - waitMs) * .05;
            if (fresh) using (var tex = res.QueryInterface<ID3D11Texture2D>()) {
              var d = tex.Description; pipe.SetSourceSize((int)d.Width, (int)d.Height);
              pipe.Copy(tex); have = true;
            }
            if (info.LastMouseUpdateTime != 0 && settings.Lens > 0) dirty = true; // the clear spot follows the pointer
            res.Dispose(); dup.ReleaseFrame();
          }
          else if (hr.Code != Vortice.DXGI.ResultCode.WaitTimeout.Code) { dup.Dispose(); dup = null; continue; }
          now = Stopwatch.GetTimestamp(); if (fresh) { moved = now; Interlocked.Increment(ref content); }
          if (!have || (!fresh && !dirty && !(active && now >= due))) continue;
          // After a new frame, leave a little slack so a repeat never squeezes in just ahead of the next one.
          due = fresh ? now + (long)(period * 1.35) : now - due > period ? now + (long)period : due + (long)period;
          dirty = false;
          if (!timing) { timed = true; pipe.Ctx.Begin(dj); pipe.Ctx.End(t0); }
          if (fresh) pipe.Shrink();
          pipe.Render(settings, rtv, w, h, area.X - mon.X, area.Y - mon.Y, new Point(Cursor.Position.X - area.X, Cursor.Position.Y - area.Y));
          if (timed) { pipe.Ctx.End(t1); pipe.Ctx.End(dj); timing = true; }
          var grab = want; if (grab != null) { want = null; grab(pipe.Read(back, w, h)); }
          Mirror(dev, factory, back, w, h);
          chain.Present(0, tear ? PresentFlags.AllowTearing : PresentFlags.Restart).CheckError(); // straight to the monitor, or at the next refresh
          ShowMirror();
          Track(chain, fresh ? info.LastPresentTime : 0);
          Interlocked.Increment(ref frames); Times?.Enqueue(Stopwatch.GetTimestamp());
          if (fresh && info.LastPresentTime != 0) lagMs += ((Stopwatch.GetTimestamp() - info.LastPresentTime) * 1000.0 / Stopwatch.Frequency - lagMs) * .05;
          if (timing && pipe.Ctx.GetData(dj, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint q) && pipe.Ctx.GetData(t0, AsyncGetDataFlags.DoNotFlush, out ulong a) && pipe.Ctx.GetData(t1, AsyncGetDataFlags.DoNotFlush, out ulong b)) {
            timing = false; if (!q.Disjoint) gpuMs += ((b - a) * 1000.0 / q.Frequency - gpuMs) * .1;
          }
        }
      } finally { dup?.Dispose(); DropMirror(); }
    }
  }
}

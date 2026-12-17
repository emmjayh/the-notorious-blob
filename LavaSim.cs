using System.Numerics;

namespace LavaLamp;

/// <summary>Mouse state in simulation (world) coordinates for one frame.</summary>
public struct MouseInput
{
    public bool Active;      // cursor is over this lamp (and over the desktop, if required)
    public Vector2 Pos;      // current position
    public Vector2 Prev;     // position last frame (for swipe segments)
    public Vector2 Vel;      // smoothed velocity, world units / second
}

public sealed class Blob
{
    public Vector2 P, V, Push;      // position, lava (thermal) velocity, mouse-induced velocity
    public float R, TargetR;        // radius (eases towards TargetR)
    public float Temp;              // 0 = cold wax, 1 = hot wax
    public float CeilingContact;    // accumulated time touching the cold upper glass
    public float TopBand;           // smooth contact envelope used for cohesion and shape
    public Vector2 Deformation;     // smoothed strain axis/amount for round wax
    public float Angle, Spin;
    public float Seed, HeatBias;
    public float SplitCooldown, MergeBlock;
    public bool Dying;
    public float RadiusBeforeRetirement;
    public bool RetiredBySlider;
    public int WaxPieces = 1; // element count for natural merge/release; mouse fragments carry 0
}

public struct Cutter
{
    public Vector2 P;
    public float R, Strength, Life, MaxLife;
}

/// <summary>
/// Lava-lamp physics: wax is heated at the "bottom" (relative to gravity), becomes buoyant and rises,
/// cools near the top and sinks again. Blobs attract/repel softly, share heat and momentum when touching,
/// can be pushed by the mouse, sliced in two by a fast swipe, and fuse back together over time.
/// World units: the shorter screen side is 1.0, so blob sizes stay constant in pixels across rotations.
/// </summary>
public sealed class LavaSim
{
    public const int MaxBlobs = 64;
    public const int MaxCutters = 24;
    const float BaseRadiusUnit = 0.075f;

    public readonly List<Blob> Blobs = new();
    readonly List<Cutter> _trail = new();
    readonly Random _rng;

    public float W { get; private set; }
    public float H { get; private set; }
    public Vector2 Up { get; private set; } = new(0, 1);
    public float Time { get; private set; }

    float _appliedSize = -1;
    float _dieTimer;
    int _requestedCount, _mergedSlots;
    float _coalescenceClock, _coalescenceDelay, _contactTime;
    Blob? _contactA, _contactB;
    public int NaturalMerges { get; private set; }
    public int NaturalReleases { get; private set; }
    int RestingCount => Math.Max(1, _requestedCount - _mergedSlots);

    public LavaSim(int pixelW, int pixelH, int seed)
    {
        _rng = new Random(seed);
        (W, H) = WorldSize(pixelW, pixelH);
    }

    static (float, float) WorldSize(int pw, int ph)
    {
        float m = Math.Max(1, Math.Min(pw, ph));
        return (pw / m, ph / m);
    }

    float Rand(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    static float BaseRadius(LavaSettings s) => BaseRadiusUnit * s.BlobSize;

    // ---------------------------------------------------------------- setup

    Blob NewBlob(LavaSettings s, bool initial)
    {
        float r = BaseRadius(s) * Rand(0.6f, 1.35f);
        var b = new Blob
        {
            R = initial ? r : r * 0.15f,
            TargetR = r,
            Seed = Rand(0f, 1f),
            HeatBias = Rand(-0.35f, 0.35f),
            Angle = Rand(0f, MathF.Tau),
            Spin = Rand(-0.25f, 0.25f),
        };
        // Spawn in the warm pool at the bottom (relative to gravity) or anywhere on first run.
        Vector2 right = new(Up.Y, -Up.X);
        Vector2 center = new(W * 0.5f, H * 0.5f);
        float extUp = Extent(Up), extRight = Extent(right);
        float along = Rand(-0.45f, 0.45f) * extRight;
        float height = initial ? Rand(-0.48f, 0.45f) : -0.48f;
        if (initial && _rng.NextDouble() < 0.5) height = Rand(-0.5f, -0.25f);
        b.P = center + right * along + Up * (height * extUp);
        b.Temp = initial ? Rand(0f, 1f) : 0.3f;
        b.V = Vector2.Zero;
        return b;
    }

    /// <summary>Length of the screen rectangle projected onto direction d.</summary>
    float Extent(Vector2 d) => MathF.Abs(d.X) * W + MathF.Abs(d.Y) * H;

    void EnsurePopulation(LavaSettings s, float dt)
    {
        // React to blob size changes.
        if (_appliedSize < 0) _appliedSize = s.BlobSize;
        if (MathF.Abs(_appliedSize - s.BlobSize) > 1e-4f)
        {
            float f = s.BlobSize / _appliedSize;
            foreach (var b in Blobs)
            {
                b.TargetR *= f;
                b.RadiusBeforeRetirement *= f;
            }
            _appliedSize = s.BlobSize;
        }

        bool first = _requestedCount == 0;
        int alive = 0;
        foreach (var b in Blobs) if (!b.Dying) alive++;
        int target = Math.Clamp(s.BlobCount, 1, 40);

        if (first)
        {
            _requestedCount = target;
            for (int i = 0; i < target; i++) Blobs.Add(NewBlob(s, true));
            return;
        }
        // Treat a deliberate slider edit as an exact new baseline, not as
        // ordinary mouse debris. Don't wait on the split/merge cooldowns.
        if (target != _requestedCount)
        {
            _requestedCount = target;
            _mergedSlots = 0;
            ResetContact();
            _coalescenceDelay = 1.0f;
            foreach (var b in Blobs) b.WaxPieces = 1;
            _dieTimer = 0.3f;
            while (alive > target)
            {
                Blob? smallest = null;
                foreach (var b in Blobs)
                    if (!b.Dying && (smallest == null || b.R < smallest.R))
                        smallest = b;
                if (smallest == null) break;
                Retire(smallest, fromSlider: true);
                alive--;
            }
            while (alive < target)
            {
                Blob? recover = null;
                foreach (var b in Blobs)
                    if (b.Dying && (recover == null || b.R > recover.R))
                        recover = b;
                if (recover != null)
                {
                    recover.Dying = false;
                    recover.RetiredBySlider = false;
                    recover.TargetR = recover.RadiusBeforeRetirement;
                }
                else if (Blobs.Count < MaxBlobs) Blobs.Add(NewBlob(s, false));
                else break;
                alive++;
            }
            return;
        }
        target = RestingCount;
        if (alive < target && Blobs.Count < MaxBlobs)
        {
            Blobs.Add(NewBlob(s, false));
        }
        else if (alive > target)
        {
            bool splitting = false;
            foreach (var b in Blobs) if (b.MergeBlock > 0) { splitting = true; break; }
            _dieTimer -= dt;
            if (!splitting && _dieTimer <= 0)
            {
                Blob? smallest = null;
                foreach (var b in Blobs) if (!b.Dying && (smallest == null || b.R < smallest.R)) smallest = b;
                if (smallest != null) Retire(smallest, fromSlider: false);
                _dieTimer = 1.2f;
            }
        }
    }

    static void Retire(Blob blob, bool fromSlider)
    {
        blob.RadiusBeforeRetirement = blob.TargetR;
        blob.Dying = true;
        blob.RetiredBySlider = fromSlider;
        blob.TargetR = 0;
    }

    // ---------------------------------------------------------------- external events

    /// <summary>
    /// Called when the monitor changed size or orientation. Content is rotated with the screen so the wax
    /// appears to have been physically turned with the monitor, then gravity pulls it back down — it sloshes.
    /// </summary>
    public void Reconfigure(int pixelW, int pixelH, int quarterTurnsCW)
    {
        var (nw, nh) = WorldSize(pixelW, pixelH);
        int k = ((quarterTurnsCW % 4) + 4) % 4;
        float rw = (k % 2 == 0) ? W : H, rh = (k % 2 == 0) ? H : W;   // old size after rotation
        Vector2 oc = new(W * 0.5f, H * 0.5f), nc = new(nw * 0.5f, nh * 0.5f);
        Vector2 scale = new(nw / rw, nh / rh);
        foreach (var b in Blobs)
        {
            Vector2 c = b.P - oc, v = b.V, pu = b.Push;
            for (int i = 0; i < k; i++)
            {
                c = RotCW(c); v = RotCW(v); pu = RotCW(pu);
                b.Deformation = RotCW(b.Deformation);
            }
            if (k != 0) { b.CeilingContact = 0f; b.TopBand = 0f; }
            b.P = nc + c * scale;
            b.V = v; b.Push = pu;
            b.Angle -= k * MathF.PI * 0.5f;
        }
        for (int i = 0; i < _trail.Count; i++) { var t = _trail[i]; t.Life = 0; _trail[i] = t; }
        W = nw; H = nh;
    }

    static Vector2 RotCW(Vector2 v) => new(v.Y, -v.X);

    /// <summary>Gives every blob a random kick (tray menu "Shake").</summary>
    public void Shake(float strength = 1f)
    {
        foreach (var b in Blobs)
        {
            float a = Rand(0, MathF.Tau);
            b.Push += new Vector2(MathF.Cos(a), MathF.Sin(a)) * Rand(0.3f, 0.9f) * strength;
            b.Spin += Rand(-3f, 3f) * strength;
            b.Temp = Math.Clamp(b.Temp + Rand(-0.25f, 0.25f), 0, 1.1f);
        }
    }

    // ---------------------------------------------------------------- simulation

    public void Step(float dt, LavaSettings s, in MouseInput mouse)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        EnsurePopulation(s, dt);
        bool mouseOn = mouse.Active && s.MouseEnabled;
        if (mouseOn && s.SliceBlobs) TrySlice(s, mouse);

        int n = Math.Clamp((int)MathF.Ceiling(dt / (1f / 120f)), 1, 8);
        float h = dt / n;
        for (int i = 0; i < n; i++) Substep(h, s, mouse, mouseOn);

        UpdateCoalescence(dt * s.Speed, s);
        UpdateTrail(dt, s, mouse, mouseOn);
        Blobs.RemoveAll(b => b.Dying && b.R < 0.004f);
    }

    void Substep(float h, LavaSettings s, in MouseInput m, bool mouseOn)
    {
        float simH = h * s.Speed;
        Time += simH;
        Vector2 up = Up;
        float minU = MathF.Min(0, up.X * W) + MathF.Min(0, up.Y * H);
        float spanU = MathF.Max(1e-4f, Extent(up));
        float baseR = BaseRadius(s);
        float buoy = 0.5f * MathF.Sqrt(s.Heat) * spanU;
        float drag = MathF.Exp(-1.4f * s.Viscosity * simH);
        float pushDecay = MathF.Exp(-2.4f * h);
        float pooling = Math.Clamp(s.TopPooling, 0f, 1f);
        float deformBlend = 1f - MathF.Exp(-4f * h);

        // --- per blob: heat, buoyancy, wander
        foreach (var b in Blobs)
        {
            float hgt = (Vector2.Dot(b.P, up) - minU) / spanU;  // 0 = bottom, 1 = top
            float thermal = MathF.Sqrt(baseR / MathF.Max(b.R, 0.01f)) * (1f + b.HeatBias) * s.Heat;
            float glass = Math.Clamp(hgt + b.R * .44f / spanU, 0f, 1.05f);
            float lid = SmoothStep(.87f, .995f, glass);
            b.TopBand = SmoothStep(.89f, .985f, glass);
            // Hot wax keeps its heat through the middle. On contacting the lid,
            // allow a short variable dwell, then let it cool and sink naturally.
            if (glass > .96f) b.CeilingContact = MathF.Min(8f, b.CeilingContact + simH);
            else b.CeilingContact = MathF.Max(0f, b.CeilingContact - 1.6f * simH);
            float dwell = pooling * (1.50f + .95f * b.Seed) * Math.Clamp(b.R / baseR, .65f, 1.6f);
            float coolingDelay = SmoothStep(dwell, dwell + .65f, b.CeilingContact);
            float heatIn = 1.06f * SmoothStep(.27f, .012f, hgt - b.R * .25f / spanU);
            float coolOut = .020f + .029f * hgt + lid * (.042f + .60f * coolingDelay);
            b.Temp += (heatIn * (1.15f - b.Temp) - coolOut * b.Temp) * thermal * simH;
            b.Temp = Math.Clamp(b.Temp, 0f, 1.15f);

            Vector2 acc = up * ((b.Temp - .43f) * buoy);
            float t = Time * .46f + b.Seed * 40f;
            acc.X += MathF.Sin(t * .9f + b.Seed * 13f) * .013f;
            acc.Y += MathF.Cos(t * .67f + b.Seed * 7f) * .007f * (1f - b.TopBand);
            b.V += acc * simH;
            b.V *= drag;

            b.Push *= pushDecay;
            b.Spin *= MathF.Exp(-1.2f * h);
            b.Angle += (b.Spin + 0.08f * (b.Seed - 0.5f)) * h;

            b.R += (b.TargetR - b.R) * MathF.Min(1f, (b.RetiredBySlider ? 8f : 2.5f) * h);
            if (b.SplitCooldown > 0) b.SplitCooldown -= h;
            if (b.MergeBlock > 0) b.MergeBlock -= h;
        }

        // --- pairwise: soft repulsion, cohesion, shared momentum and heat
        int count = Blobs.Count;
        for (int i = 0; i < count; i++)
        {
            var a = Blobs[i];
            if (a.RetiredBySlider) continue;
            for (int j = i + 1; j < count; j++)
            {
                var b = Blobs[j];
                if (b.RetiredBySlider) continue;
                Vector2 d = b.P - a.P;
                float rs = a.R + b.R;
                float dist2 = d.LengthSquared();
                float pairTop = MathF.Min(a.TopBand, b.TopBand);
                float topWax = (a.MergeBlock <= 0f && b.MergeBlock <= 0f) ?
                    pairTop * pooling * (.45f + .55f * s.Gooeyness) : 0f;
                float interactionRange = 1.4f + .65f * topWax;
                if (dist2 > rs * rs * interactionRange * interactionRange) continue;
                float dist = MathF.Sqrt(dist2);
                Vector2 nrm = dist > 1e-5f ? d / dist : new Vector2(1, 0);
                float ma = a.R * a.R, mb = b.R * b.R, inv = 1f / MathF.Max(ma + mb, 1e-8f);
                float wa = mb * inv, wb = ma * inv;   // lighter blob moves more

                float rest = rs * (.78f - .11f * topWax);
                float f;
                if (dist < rest) f = -(rest - dist) / MathF.Max(rs, 1e-5f) * 1.8f;
                else f = (.10f + 2.1f * topWax) *
                    Math.Clamp(1f - (dist - rest) / (rs * interactionRange - rest), 0f, 1f);
                a.V += nrm * (f * wa * simH);
                b.V -= nrm * (f * wb * simH);

                if (dist < rs * 0.9f)
                {
                    Vector2 dv = (b.V - a.V) * MathF.Min(1f, (1.5f + 3f * topWax) * simH);
                    a.V += dv * wa; b.V -= dv * wb;
                    float dT = (b.Temp - a.Temp) * MathF.Min(1f, 0.5f * simH);
                    a.Temp += dT * wa; b.Temp -= dT * wb;
                }
            }
        }

        // --- fuse split pieces back together when there are more blobs than requested
        int alive = 0;
        foreach (var b in Blobs) if (!b.Dying) alive++;
        if (alive > RestingCount) TryMerge();

        // --- mouse: the cursor is a solid rod that shoves and drags the wax
        if (mouseOn)
        {
            float rm = 0.09f * s.MouseRadius;
            float react = s.Reactivity;
            foreach (var b in Blobs)
            {
                Vector2 q = ClosestOnSegment(m.Prev, m.Pos, b.P);
                Vector2 d = b.P - q;
                float reach = rm + b.R;
                float dist2 = d.LengthSquared();
                if (dist2 >= reach * reach) continue;
                float dist = MathF.Sqrt(dist2);
                float w = 1f - dist / reach;
                w = w * w * (3f - 2f * w);
                Vector2 nrm = dist > 1e-5f ? d / dist : new Vector2(-m.Vel.Y, m.Vel.X).SafeNormalize();
                b.Push += nrm * (w * 7f * react * h);
                b.Push += (m.Vel * 0.9f - b.Push) * MathF.Min(1f, w * 5f * react * h);
                b.Spin += (nrm.X * m.Vel.Y - nrm.Y * m.Vel.X) * w * 14f * react * h;
            }
        }

        // --- integrate and keep inside the screen
        foreach (var b in Blobs)
        {
            b.P += b.V * simH + b.Push * h;
            float mg = b.R * 0.35f;
            if (b.P.X < mg) { b.P.X = mg; if (b.V.X < 0) b.V.X *= -0.2f; if (b.Push.X < 0) b.Push.X *= -0.35f; }
            if (b.P.X > W - mg) { b.P.X = W - mg; if (b.V.X > 0) b.V.X *= -0.2f; if (b.Push.X > 0) b.Push.X *= -0.35f; }
            if (b.P.Y < mg) { b.P.Y = mg; if (b.V.Y < 0) b.V.Y *= -0.2f; if (b.Push.Y < 0) b.Push.Y *= -0.35f; }
            float topMargin = MathF.Min(.45f * b.R, H * .45f);
            if (b.P.Y > H - topMargin)
            {
                b.P.Y = H - topMargin;
                if (b.V.Y > 0) b.V.Y = 0f; // no elastic bounce off the glass
                if (b.Push.Y > 0) b.Push.Y = 0f;
            }

            Vector2 motion = b.V + b.Push * .65f;
            float strain = MathF.Min(.32f, motion.Length() * .90f);
            Vector2 targetStrain = motion.SafeNormalize() * strain;
            // Axis-aligned elongation relaxes sideways while held against the lid.
            if (b.TopBand > 0f)
                targetStrain = Vector2.Lerp(targetStrain, new Vector2(.07f + .15f * pooling, 0f), b.TopBand);
            if (Vector2.Dot(targetStrain, b.Deformation) < 0f) targetStrain = -targetStrain;
            b.Deformation = Vector2.Lerp(b.Deformation, targetStrain, deformBlend);
        }
    }

    void TrySlice(LavaSettings s, in MouseInput m)
    {
        float speed = m.Vel.Length();
        if (speed < 0.9f) return;
        Vector2 dir = m.Vel / speed, perp = new(-dir.Y, dir.X);
        float minR = BaseRadius(s) * 0.42f;
        int count = Blobs.Count;
        for (int i = 0; i < count && Blobs.Count < MaxBlobs; i++)
        {
            var b = Blobs[i];
            if (b.Dying || b.SplitCooldown > 0 || b.R < minR) continue;
            Vector2 q = ClosestOnSegment(m.Prev, m.Pos, b.P);
            if (Vector2.Distance(q, b.P) > b.R * 0.6f) continue;

            float r2 = b.R / MathF.Sqrt(2f);
            float targetR = b.TargetR / MathF.Sqrt(2f);            // conserve settled area as well
            float impulse = 0.22f + speed * 0.04f;
            var nb = new Blob
            {
                P = b.P - perp * (r2 * 0.6f), V = b.V, Push = b.Push - perp * impulse + dir * speed * 0.08f,
                R = r2, TargetR = targetR, WaxPieces = 0, Temp = b.Temp, Angle = b.Angle, Spin = -b.Spin - 2f,
                Seed = Rand(0, 1), HeatBias = b.HeatBias, SplitCooldown = 0.6f, MergeBlock = 3.5f,
            };
            b.P += perp * (r2 * 0.6f);
            b.Push += perp * impulse + dir * speed * 0.08f;
            b.R = r2; b.TargetR = targetR;
            b.Spin += 2f;
            b.SplitCooldown = 0.6f; b.MergeBlock = 3.5f;
            Blobs.Add(nb);
        }
    }

    void TryMerge()
    {
        int count = Blobs.Count;
        for (int i = 0; i < count; i++)
        {
            var a = Blobs[i];
            if (a.Dying || a.MergeBlock > 0) continue;
            for (int j = i + 1; j < count; j++)
            {
                var b = Blobs[j];
                if (b.Dying || b.MergeBlock > 0) continue;
                if (Vector2.Distance(a.P, b.P) > MathF.Max(a.R, b.R) * 0.55f) continue;
                MergeInto(a,b);
                return;   // one merge per substep keeps it gradual
            }
        }
    }

    void MergeInto(Blob a, Blob b)
    {
        if (b.TargetR > a.TargetR) (a,b) = (b,a); // larger blob keeps its texture/rotation
        float ma = a.TargetR * a.TargetR, mb = b.TargetR * b.TargetR;
        float share = mb / MathF.Max(ma + mb, 1e-8f);
        a.P = Vector2.Lerp(a.P,b.P,share);
        a.V = Vector2.Lerp(a.V,b.V,share);
        a.Push = Vector2.Lerp(a.Push,b.Push,share);
        a.Temp = a.Temp+(b.Temp-a.Temp)*share;
        a.HeatBias = a.HeatBias+(b.HeatBias-a.HeatBias)*share;
        a.CeilingContact = a.CeilingContact+(b.CeilingContact-a.CeilingContact)*share;
        a.R = MathF.Sqrt(a.R*a.R+b.R*b.R);
        a.TargetR = MathF.Sqrt(ma+mb);
        a.WaxPieces += b.WaxPieces;
        a.SplitCooldown = 1.1f;
        a.MergeBlock = MathF.Max(a.MergeBlock,.85f);
        Blobs.Remove(b);
    }

    void ResetContact() { _contactA = _contactB = null; _contactTime = 0f; }

    void UpdateCoalescence(float dt,LavaSettings s)
    {
        _coalescenceDelay = MathF.Max(0,_coalescenceDelay-dt);
        _coalescenceClock += dt;
        if (_coalescenceClock < .045f) return; // bounded check, not part of the 120 Hz inner loop
        float checkTime = _coalescenceClock;
        _coalescenceClock = 0f;
        if (_coalescenceDelay > 0f) return;
        int alive = 0;
        foreach (var b in Blobs) if (!b.Dying) alive++;
        if (alive != RestingCount) { ResetContact(); return; } // let mouse-created fragments settle first

        if (_mergedSlots > 0 && Blobs.Count < MaxBlobs)
        {
            foreach (var b in Blobs)
            {
                if (b.Dying || b.WaxPieces < 2 || b.MergeBlock > 0f) continue;
                float h = b.P.Y / H;
                bool sinking = h < .83f && b.Temp < .35f && b.V.Y < -.035f;
                bool reheating = h > .14f && h < .46f && b.Temp > .69f && b.V.Y > .043f;
                if (s.NaturalMerging && !sinking && !reheating) continue;
                ReleaseWax(b);
                _mergedSlots--;
                NaturalReleases++;
                _coalescenceDelay = .42f;
                ResetContact();
                return;
            }
        }

        float goo = Math.Clamp(s.Gooeyness,0f,1f);
        if (!s.NaturalMerging || goo < .02f || alive <= Math.Max(1,(_requestedCount+1)/2))
        { ResetContact(); return; }
        Blob? bestA = null, bestB = null;
        float bestScore = float.MaxValue;
        float maxSize = BaseRadius(s)*2.75f;
        for (int i=0;i<Blobs.Count;i++)
        {
            var a=Blobs[i];
            if (a.Dying || a.MergeBlock>0f || a.WaxPieces==0) continue;
            for (int j=i+1;j<Blobs.Count;j++)
            {
                var b=Blobs[j];
                if (b.Dying || b.MergeBlock>0f || b.WaxPieces==0 ||
                    a.TargetR*a.TargetR+b.TargetR*b.TargetR>maxSize*maxSize) continue;
                float radius = a.R+b.R;
                float top = MathF.Min(a.TopBand,b.TopBand);
                float reach = radius*(.76f+.09f*goo+.09f*top);
                float ds=Vector2.DistanceSquared(a.P,b.P);
                if (ds>reach*reach) continue;
                var dv=(a.V+a.Push*.45f)-(b.V+b.Push*.45f);
                float threshold=.14f+.17f*goo+.08f*top;
                if (dv.LengthSquared()>threshold*threshold) continue;
                float score = ds/(radius*radius)-.12f*top;
                if (ReferenceEquals(a,_contactA)&&ReferenceEquals(b,_contactB))score-=.35f;
                if (score>=bestScore)continue;
                bestScore=score;bestA=a;bestB=b;
            }
        }
        if (bestA is null || bestB is null) {ResetContact();return;}
        if (!ReferenceEquals(bestA,_contactA)||!ReferenceEquals(bestB,_contactB))
        { _contactA=bestA; _contactB=bestB; _contactTime=0f; }
        _contactTime+=checkTime;
        float dwell=(.78f-.43f*goo)*(1f-.37f*MathF.Min(bestA.TopBand,bestB.TopBand));
        if(_contactTime<dwell)return;
        MergeInto(bestA,bestB);
        _mergedSlots++;
        NaturalMerges++;
        _coalescenceDelay=.28f;
        ResetContact();
    }

    void ReleaseWax(Blob b)
    {
        float fraction=b.WaxPieces==2?.43f:Math.Clamp(1f/b.WaxPieces,.25f,.41f);
        float part=MathF.Sqrt(fraction), body=MathF.Sqrt(1f-fraction);
        Vector2 side=new Vector2(b.V.Y,-b.V.X).SafeNormalize();
        if(MathF.Abs(side.X)<.2f)side=new Vector2(1,0);
        if(b.Seed>.5f)side=-side;
        float span=b.R*.84f;
        var separated=new Blob
        {
            P=b.P+side*(span*(1f-fraction)), V=b.V+side*(.14f*(1f-fraction)), Push=b.Push,
            R=b.R*part,TargetR=b.TargetR*part, Temp=b.Temp, HeatBias=b.HeatBias, Angle=b.Angle,
            Seed=Rand(0f,1f), Spin=-b.Spin, WaxPieces=1, MergeBlock=2.1f, SplitCooldown=.68f,
            Deformation=b.Deformation
        };
        b.P-=side*(span*fraction);
        b.V-=side*(.14f*fraction);
        b.R*=body; b.TargetR*=body; b.WaxPieces--;
        b.MergeBlock=2.1f; b.SplitCooldown=.68f;
        Blobs.Add(separated);
    }

    void UpdateTrail(float dt, LavaSettings s, in MouseInput m, bool mouseOn)
    {
        for (int i = _trail.Count - 1; i >= 0; i--)
        {
            var c = _trail[i];
            c.Life -= dt;
            if (c.Life <= 0) _trail.RemoveAt(i); else _trail[i] = c;
        }
        if (!mouseOn || !s.CursorCutsThrough) return;
        float speed = m.Vel.Length();
        if (speed < 0.08f) return;
        float rc = 0.045f * s.MouseRadius;
        Vector2 seg = m.Pos - m.Prev;
        float len = seg.Length();
        int steps = Math.Clamp((int)MathF.Ceiling(len / (rc * 0.7f)), 1, 6);
        float strength = Math.Clamp(speed * 0.45f, 0.25f, 1.1f);
        for (int k = steps; k >= 1; k--)
        {
            _trail.Add(new Cutter
            {
                P = m.Prev + seg * (k / (float)steps),
                R = rc * 0.85f, Strength = strength, Life = 0.45f, MaxLife = 0.45f,
            });
        }
        while (_trail.Count > MaxCutters - 1) _trail.RemoveAt(0);
    }

    // ---------------------------------------------------------------- export for the shader

    /// <summary>Packs blobs into two vec4 arrays. A = (x, y, radius, temperature), B = (vx, vy, angle, seed).</summary>
    public int ExportBlobs(float[] a, float[] b, BlobShape shape = BlobShape.Stretchy)
    {
        int n = Math.Min(Blobs.Count, MaxBlobs);
        for (int i = 0; i < n; i++)
        {
            var bl = Blobs[i];
            int o = i * 4;
            a[o] = bl.P.X; a[o + 1] = bl.P.Y; a[o + 2] = MathF.Max(bl.R, 1e-4f); a[o + 3] = Math.Clamp(bl.Temp, 0, 1);
            Vector2 vel = shape == BlobShape.Round ? bl.Deformation : bl.V + bl.Push * .6f;
            b[o] = vel.X; b[o + 1] = vel.Y; b[o + 2] = bl.Angle; b[o + 3] = bl.Seed;
        }
        return n;
    }

    /// <summary>Packs negative-field "cutters" (cursor rod + fading swipe trail). (x, y, radius, strength)</summary>
    public int ExportCutters(float[] c, LavaSettings s, in MouseInput m)
    {
        int n = 0;
        if (m.Active && s.MouseEnabled && s.CursorCutsThrough)
        {
            c[0] = m.Pos.X; c[1] = m.Pos.Y; c[2] = 0.045f * s.MouseRadius; c[3] = 0.9f;
            n = 1;
        }
        for (int i = _trail.Count - 1; i >= 0 && n < MaxCutters; i--)
        {
            var t = _trail[i];
            float life = t.Life / t.MaxLife;
            int o = n * 4;
            c[o] = t.P.X; c[o + 1] = t.P.Y; c[o + 2] = t.R * (0.6f + 0.4f * life); c[o + 3] = t.Strength * life * life;
            n++;
        }
        return n;
    }

    // ---------------------------------------------------------------- math helpers

    static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    static Vector2 ClosestOnSegment(Vector2 a, Vector2 b, Vector2 p)
    {
        Vector2 ab = b - a;
        float l2 = ab.LengthSquared();
        if (l2 < 1e-10f) return a;
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return a + ab * t;
    }
}

internal static class VecExt
{
    public static Vector2 SafeNormalize(this Vector2 v)
    {
        float l = v.Length();
        return l > 1e-6f ? v / l : new Vector2(0, 1);
    }
}

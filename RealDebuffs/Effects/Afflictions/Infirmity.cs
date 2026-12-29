namespace RealDebuffs.Effects;

public sealed class InfirmityEffect : AfflictionEffect
{
    public InfirmityEffect() : base(DebuffKind.Infirmity, "Infirmity", "Healing light flies to you, strikes a film you cannot see until it is touched, greys, and falls as ash.",
        DrawsFirst - 1, Status("Infirmity"), ["infirm", "infirmity", "frail"], "region.refused-healing", vignette: 0xFF303830, thickness: 0.22f, strength: 0.45f) { }
}

internal sealed class RegionRefusedHealing : AfflictionLook
{
    public override string Name => "region.refused-healing";

    const float Every = 1.9f, Flight = 1.0f, After = 2.6f;

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        fx.Lens(FxLens.Grade, a * 0.85f, 0.42f, 0.15f, Raw(236, 240, 236), d3: new(0.25f, 0.2f, 0.20f, 0f), d4: new(0.08f, 0f, 0.45f, 1f));
        if (w.TryBodyRect(s.Size, 0.1f, out var blo, out var bhi))
            fx.World(FxWorld.Pallor, a, blo, bhi, 0.45f * Smooth(Saturate(age / 1.5f)), color: Raw(170, 174, 170), d3: new(0f, 0f, 0f, 0f), top: true);

        Vector3 centre = (body[Joint.Pelvis] + body[Joint.Chest]) * 0.5f;
        float rx = 0.50f * k, ry = 1.02f * k;
        float struckFor = -1f;
        Vector3 struck = w.Forward * -1f;

        int newest = (int)(age / Every);
        for (int n = newest; n >= Math.Max(0, newest - 2); n--)
        {
            int seed = unchecked(s.Seed + n * 7919);
            float t = age - n * Every;
            if (t > Flight + After) continue;
            // it comes from the camera's side of you and above, so the meeting is seen
            Vector3 dir = Toward(centre, w.Eye) * 0.55f + w.Right * ((n & 1) == 0 ? 0.9f : -0.9f) + new Vector3(0f, 0.15f + 0.55f * Hash01(seed + 1), 0f);
            dir = Vector3.Normalize(dir);
            Vector3 unit = Vector3.Normalize(new Vector3(dir.X * rx, dir.Y * ry, dir.Z * rx));
            Vector3 contact = centre + new Vector3(unit.X * rx, unit.Y * ry, unit.Z * rx);
            Vector3 start = contact + dir * (1.35f * k) + new Vector3(0f, 0.35f * k, 0f);
            Vector3 side = Vector3.Normalize(Vector3.Cross(dir, Vector3.UnitY));
            Vector3 lift = Vector3.Cross(side, dir);
            Vector3 Along(float x)
            {
                float left = 1f - x;
                float coil = x * 9f + n * 2f;
                return Vector3.Lerp(start, contact, Pow(x, 1.5f)) + (side * Cos(coil) + lift * Sin(coil)) * (0.20f * k * left);
            }

            if (t < Flight)
            {
                float x = t / Flight;
                for (int strand = 0; strand < 14; strand++)
                {
                    float x0 = x - strand * 0.028f, x1 = x0 - 0.028f;
                    if (x1 < 0f) break;
                    float f = 1f - strand / 14f;
                    fx.Spark(FxSpark.Mote, Along(x1), Along(x0), 0.020f * k * f * f, 0.022f * k * f, Rgb(s, 190, 255, 160, a * f), 1.0f, seed + strand, glow: 3f);
                }
                Vector3 head = Along(x);
                fx.Spark(FxSpark.Mote, head, head, 0.055f * k, 0.055f * k, Rgb(s, 255, 240, 190, a * Saturate(x * 4f)), 1.6f, seed, glow: 4f);
                for (int i = 0; i < 7; i++)
                {
                    float phase = age * 5f + i * Tau / 7f;
                    Vector3 p = head + (side * Cos(phase) + lift * Sin(phase)) * (0.085f * k * (0.6f + 0.4f * Sin(age * 7f + i)));
                    fx.Spark(FxSpark.Mote, p, p, 0.008f * k, 0.008f * k, Rgb(s, 255, 226, 150, a * Saturate(x * 3f)), 1.5f, seed + i, glow: 3f);
                }
                // its warmth falls on you as it nears
                if (w.TrySphereRect(centre, 1.6f * k, s.Size, out var llo, out var lhi))
                    fx.World(FxWorld.Light, a * Saturate(x * 1.6f), llo, lhi, 1.1f, color: Rgb(s, 255, 222, 150), d3: new(head, 0.9f * x * x), d4: default, d5: default);
                continue;
            }

            float since = t - Flight;
            if (since < struckFor || struckFor < 0f) { struckFor = since; struck = unit; }
            // the light dies and what it was falls as ash
            for (int i = 0; i < 30; i++)
            {
                int fs = seed + i * 97;
                Vector3 v = (Scatter(fs) + unit * 0.9f) * (0.20f + 0.45f * Hash01(fs + 3)) * k;
                float drag = (1f - Exp(-since * 2.6f)) / 2.6f;
                float fall = 0.50f * (since - drag * 0.9f);
                Vector3 p = contact + v * drag + new Vector3(Sin(since * 3f + i) * 0.03f * since, -fall * (0.7f + 0.6f * Hash01(fs + 7)), 0f);
                bool down = p.Y < body.Root.Y + 0.01f;
                if (down) p.Y = body.Root.Y + 0.01f;
                float grey = Smooth(Saturate(since / 0.45f));
                uint col = LerpColor(Rgb(s, 236, 255, 196), Raw(118, 116, 112), grey);
                float fade = a * (1f - Smooth(Saturate((since - After * 0.6f) / (After * 0.4f))));
                float r = (0.019f + 0.026f * Hash01(fs + 9)) * k;
                fx.Spark(FxSpark.Ash, p, p, r, r, WithAlpha(col, fade), 1f, fs, minPx: 1.0f);
                if (grey < 0.7f) fx.Spark(FxSpark.Mote, p, p, r * 0.7f, r * 0.7f, Rgb(s, 255, 220, 140, fade * (1f - grey / 0.7f)), 1.3f, fs, glow: 2.5f);
            }
        }

        if (w.TrySphereRect(centre, ry, s.Size, out var lo, out var hi))
        {
            float grey = struckFor < 0f ? 0.2f : Saturate(struckFor / 0.8f);
            float strength = struckFor < 0f ? 0.05f : 0.06f + 0.94f * Exp(-struckFor / 0.55f);   // unseen until touched
            fx.World(FxWorld.Membrane, a, lo, hi, color: Rgb(s, 214, 236, 214),
                     d3: new(centre, rx), d4: new(struck, ry), d5: new(grey, struckFor, strength, 0f), top: true);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px;
        Vector2 size = s.Size, centre = size * 0.5f;
        fx.Drain(a, 0.42f, 0.15f);
        for (int i = 0; i < 30; i++)
        {
            float u = Life(s, i, 3.4f + 1.8f * Hash01(i * 37), out int seed);
            Vector2 from = new(Hash01(seed + 1) * size.X, size.Y + 30f * px);
            Vector2 to = Vector2.Lerp(from, centre, HashRange(seed + 2, 0.36f, 0.58f));
            const float Turn = 0.55f;
            float rise = Smooth(Saturate(u / Turn)), fall = Saturate((u - Turn) / (1f - Turn));
            Vector2 at = Vector2.Lerp(from, to, rise) + new Vector2(Sin(u * 9f + i) * 16f * px, fall * fall * 190f * px);
            float grey = Smooth(Saturate((u - Turn + 0.08f) / 0.16f));
            uint col = LerpColor(Rgb(s, 190, 255, 150), Raw(124, 120, 114), grey);
            float k = a * Appear(u, 0.12f, 0.80f);
            float r = HashRange(seed + 3, 6f, 13f) * px * (1f - 0.35f * fall);
            if (grey < 0.5f) fx.Sprite(FxSprite.Orb, at, new(r * 2.6f, r * 2.6f), WithAlpha(col, k * (1f - grey)), seed);
            else fx.Sprite(FxSprite.Flake, at, new(r, r * 0.6f), WithAlpha(col, k), seed, rotation: u * 11f + i);
        }
    }
}

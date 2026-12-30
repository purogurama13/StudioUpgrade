// Briksy Preview Maker - takes pictures of maps and toolbox models that look like the studio.
// Brick shapes follow Workshop's brick_emit script; textures and shape files come from the player.
//
//   "Preview Maker.exe"                                   opens the window
//   "Preview Maker.exe" model.brk picture.png [w h] [studio|sky|dark|clear]
//   "Preview Maker.exe" --toolbox [--missing]             pictures for every toolbox model
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

public struct P3
{
    public double X, Y, Z;
    public P3(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static P3 operator +(P3 a, P3 b) { return new P3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
    public static P3 operator -(P3 a, P3 b) { return new P3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
    public static P3 operator *(P3 a, double k) { return new P3(a.X * k, a.Y * k, a.Z * k); }
    public double Dot(P3 b) { return X * b.X + Y * b.Y + Z * b.Z; }
    public P3 Cross(P3 b) { return new P3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
    public double Length { get { return Math.Sqrt(Dot(this)); } }
    public P3 Unit { get { double l = Length; return l == 0 ? this : this * (1 / l); } }
}

public class Brick
{
    public double X, Y, Z, W, D, H, A, Rot, LightRange;
    public P3 Color, LightColor;
    public string Shape = "";
}

public class Tri
{
    public P3 A, B, C, N, Color;
    public double Au, Av, Bu, Bv, Cu, Cv, Alpha;
    public Texture Tex;
}

/// <summary>A tiling texture with smaller copies, so far away studs don't flicker.</summary>
public class Texture
{
    readonly List<float[]> levels = new List<float[]>();
    readonly List<int> sizes = new List<int>();

    public Texture(string file)
    {
        const int n = 256;
        var data = new float[n * n * 3];
        using (var src = new Bitmap(file)) using (var b = new Bitmap(n, n, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(b))
            using (var ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, n, n), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    Color c = b.GetPixel(x, y); int o = (y * n + x) * 3;
                    data[o] = c.R / 255f; data[o + 1] = c.G / 255f; data[o + 2] = c.B / 255f;
                }
        }
        levels.Add(data); sizes.Add(n);
        for (int m = n / 2; m >= 1; m /= 2)
        {
            float[] up = levels[levels.Count - 1]; int s = m * 2; var d = new float[m * m * 3];
            for (int y = 0; y < m; y++) for (int x = 0; x < m; x++) for (int k = 0; k < 3; k++)
                        d[(y * m + x) * 3 + k] = (up[(y * 2 * s + x * 2) * 3 + k] + up[(y * 2 * s + x * 2 + 1) * 3 + k] + up[((y * 2 + 1) * s + x * 2) * 3 + k] + up[((y * 2 + 1) * s + x * 2 + 1) * 3 + k]) / 4;
            levels.Add(d); sizes.Add(m);
        }
    }

    void Level(int l, double u, double v, double weight, ref double r, ref double g, ref double b)
    {
        int n = sizes[l]; float[] d = levels[l];
        double x = (u - Math.Floor(u)) * n - 0.5, y = (v - Math.Floor(v)) * n - 0.5;
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y); double fx = x - x0, fy = y - y0;
        int x1 = (x0 + 1) & (n - 1), y1 = (y0 + 1) & (n - 1); x0 &= n - 1; y0 &= n - 1;
        int a = (y0 * n + x0) * 3, c = (y0 * n + x1) * 3, e = (y1 * n + x0) * 3, f = (y1 * n + x1) * 3;
        double wa = (1 - fx) * (1 - fy) * weight, wc = fx * (1 - fy) * weight, we = (1 - fx) * fy * weight, wf = fx * fy * weight;
        r += d[a] * wa + d[c] * wc + d[e] * we + d[f] * wf;
        g += d[a + 1] * wa + d[c + 1] * wc + d[e + 1] * we + d[f + 1] * wf;
        b += d[a + 2] * wa + d[c + 2] * wc + d[e + 2] * we + d[f + 2] * wf;
    }

    /// <summary>texels = how much of the texture (0..1) one pixel covers.</summary>
    public void Sample(double u, double v, double texels, out double r, out double g, out double b)
    {
        r = g = b = 0;
        double l = Math.Max(0, Math.Min(levels.Count - 1.001, Math.Log(Math.Max(texels * 256, 1e-6), 2)));
        int i = (int)l; double f = l - i;
        Level(i, u, v, 1 - f, ref r, ref g, ref b);
        if (f > 0) Level(i + 1, u, v, f, ref r, ref g, ref b);
    }
}

public class Assets
{
    public Texture Stud, Under, Slope, Spawn;
    readonly Dictionary<string, List<P3>> meshes = new Dictionary<string, List<P3>>();

    public Assets(string dir)
    {
        Stud = new Texture(Path.Combine(dir, "bkg_stud.png"));
        Under = new Texture(Path.Combine(dir, "bkg_stud_under.png"));
        Slope = new Texture(Path.Combine(dir, "bkg_slope.png"));
        Spawn = new Texture(Path.Combine(dir, "bkg_spawnpoint.png"));
        foreach (string f in Directory.GetFiles(dir, "*.d3d"))
        {
            // GameMaker model file: lines starting with 8 are triangle corners
            var list = new List<P3>();
            foreach (string line in File.ReadAllLines(f))
            {
                string[] p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 && p[0] == "8") list.Add(new P3(Scene.Num(p[1]), Scene.Num(p[2]), Scene.Num(p[3])));
            }
            meshes[Path.GetFileNameWithoutExtension(f)] = list;
        }
    }
    public List<P3> Mesh(string name) { return meshes[name]; }
}

public class Scene
{
    public List<Brick> Bricks = new List<Brick>();
    public List<Tri> Solid = new List<Tri>(), Clear = new List<Tri>();
    public P3 Ambient, Ground = new P3(0.2, 0.51, 0.141), Sky = new P3(0.494, 0.698, 0.902);
    public double GroundAlpha = 1, BaseSize = 100, Sun = 400;
    public P3 Min, Max;

    public static double Num(string s) { double d; double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d); return d; }

    /// <summary>center: put a toolbox model in the middle of the baseplate, whatever position it was saved at.</summary>
    public Scene(string file, Assets assets, bool center)
    {
        string[] lines = File.ReadAllLines(file, Encoding.GetEncoding(1252));
        if (lines.Length == 0 || !lines[0].StartsWith("B R I C K  W O R K S H O P")) throw new Exception("This is not a map or model made with Workshop.");
        Brick last = null;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd(); string[] p = line.Trim().Split(' ');
            if (i < 7)
            {
                // Workshop saves these two colours as blue, green, red
                if (i == 2 && p.Length >= 3) Ambient = new P3(Num(p[2]), Num(p[1]), Num(p[0]));
                if (i == 3 && p.Length >= 3) { Ground = new P3(Num(p[2]), Num(p[1]), Num(p[0])); if (p.Length > 3) GroundAlpha = Num(p[3]); }
                if (i == 4 && p.Length >= 3) Sky = new P3(Num(p[0]), Num(p[1]), Num(p[2]));
                if (i == 5) BaseSize = Num(p[0]);
                if (i == 6) Sun = Num(p[0]);
                continue;
            }
            if (line.StartsWith("\t"))
            {
                if (last == null) continue;
                if (p[0] == "+ROT" && p.Length > 1) last.Rot = Num(p[1]);
                else if (p[0] == "+SHAPE" && p.Length > 1) last.Shape = p[1];
                else if (p[0] == "+LIGHT" && p.Length == 5) { last.LightColor = new P3(Num(p[1]), Num(p[2]), Num(p[3])); last.LightRange = Num(p[4]); }
            }
            else
            {
                last = null;
                if (p.Length != 10 || line.StartsWith(">")) continue;
                last = new Brick { X = Num(p[0]), Y = Num(p[1]), Z = Num(p[2]), W = Num(p[3]), D = Num(p[4]), H = Num(p[5]), Color = new P3(Num(p[6]), Num(p[7]), Num(p[8])), A = Num(p[9]) };
                Bricks.Add(last);
            }
        }
        if (Bricks.Count == 0) throw new Exception("There are no bricks in this file.");
        Measure();
        if (center)
        {
            double dx = Math.Round((Min.X + Max.X) / 2), dy = Math.Round((Min.Y + Max.Y) / 2), dz = Min.Z;
            foreach (Brick b in Bricks) { b.X -= dx; b.Y -= dy; b.Z -= dz; }
            Measure();
            // a model has no world of its own, so use a new map's
            Ambient = new P3(); Ground = new P3(0.2, 0.51, 0.141); Sky = new P3(0.494, 0.698, 0.902); GroundAlpha = 1; Sun = 400;
            BaseSize = Math.Max(100, 2 * Math.Ceiling(Math.Max(Max.X - Min.X, Max.Y - Min.Y)));
        }
        foreach (Brick b in Bricks) new Shaper(this, b, assets).Build();
    }

    void Measure()
    {
        Min = new P3(1e9, 1e9, 1e9); Max = new P3(-1e9, -1e9, -1e9);
        foreach (Brick b in Bricks)
        {
            Min = new P3(Math.Min(Min.X, b.X), Math.Min(Min.Y, b.Y), Math.Min(Min.Z, b.Z));
            Max = new P3(Math.Max(Max.X, b.X + b.W), Math.Max(Max.Y, b.Y + b.D), Math.Max(Max.Z, b.Z + b.H));
        }
    }
}

/// <summary>The same shapes as Workshop's brick_emit, batch_floor, batch_wall, batch_cyl and batch_mesh.</summary>
class Shaper
{
    readonly Scene scene; readonly Brick b; readonly Assets assets; readonly Texture[] tex;
    readonly double cos, sin, lw, ld;

    public Shaper(Scene s, Brick brick, Assets a)
    {
        scene = s; b = brick; assets = a;
        tex = new[] { a.Stud, a.Under, null, a.Slope, a.Spawn };
        lw = b.W; ld = b.D;
        if (b.Rot % 180 != 0) { lw = b.D; ld = b.W; }
        cos = Math.Cos(b.Rot * Math.PI / 180); sin = Math.Sin(b.Rot * Math.PI / 180);
    }

    P3 Place(double x, double y, double z)
    {
        double dx = x - lw / 2, dy = y - ld / 2;
        return new P3(b.X + b.W / 2 + dx * cos + dy * sin, b.Y + b.D / 2 - dx * sin + dy * cos, b.Z + z);
    }

    void T(int layer, double x1, double y1, double z1, double u1, double v1, double x2, double y2, double z2, double u2, double v2, double x3, double y3, double z3, double u3, double v3)
    {
        P3 p = Place(x1, y1, z1), q = Place(x2, y2, z2), r = Place(x3, y3, z3), n = (q - p).Cross(r - p);
        if (n.Length < 1e-12) return;
        var t = new Tri { A = p, B = q, C = r, N = n.Unit, Au = u1, Av = v1, Bu = u2, Bv = v2, Cu = u3, Cv = v3, Color = b.Color, Alpha = b.A, Tex = tex[layer] };
        (b.A < 1 ? scene.Clear : scene.Solid).Add(t);
    }
    void Flat(P3 p, P3 q, P3 r) { T(2, p.X, p.Y, p.Z, 0, 0, q.X, q.Y, q.Z, 0, 0, r.X, r.Y, r.Z, 0, 0); }
    void Both(P3 p, P3 q, P3 r) { Flat(p, q, r); Flat(p, r, q); }
    void Floor(int k, double x1, double y1, double z1, double x2, double y2, double z2, double h, double v)
    {
        T(k, x1, y1, z1, 0, 0, x1, y2, z1, 0, v, x2, y2, z2, h, v);
        T(k, x1, y1, z1, 0, 0, x2, y2, z2, h, v, x2, y1, z2, h, 0);
    }
    void Wall(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        T(2, x1, y1, z1, 0, 0, x2, y2, z1, 1, 0, x2, y2, z2, 1, 1);
        T(2, x1, y1, z1, 0, 0, x2, y2, z2, 1, 1, x1, y1, z2, 0, 1);
    }
    void Sides(double w, double d, double z1, double z2) { Wall(0, 0, z1, w, 0, z2); Wall(w, 0, z1, w, d, z2); Wall(w, d, z1, 0, d, z2); Wall(0, d, z1, 0, 0, z2); }
    void Cyl(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2, rx = (x2 - x1) / 2, ry = (y2 - y1) / 2;
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI / 6, c = a + Math.PI / 6;
            double ax = cx + rx * Math.Cos(a), ay = cy + ry * Math.Sin(a), bx = cx + rx * Math.Cos(c), by = cy + ry * Math.Sin(c);
            Flat(new P3(ax, ay, z1), new P3(bx, by, z1), new P3(bx, by, z2));
            Flat(new P3(ax, ay, z1), new P3(bx, by, z2), new P3(ax, ay, z2));
            Flat(new P3(cx, cy, z2), new P3(ax, ay, z2), new P3(bx, by, z2));
            Flat(new P3(cx, cy, z1), new P3(bx, by, z1), new P3(ax, ay, z1));
        }
    }
    void Mesh(string name, double ox, double oy, double oz, double sx, double sy, double sz, double lift)
    {
        if (sx <= 0 || sy <= 0 || sz <= 0) return;
        List<P3> m = assets.Mesh(name); var p = new P3[3];
        for (int i = 0; i + 2 < m.Count; i += 3)
        {
            // in the shape files y points up
            for (int j = 0; j < 3; j++) { P3 v = m[i + j]; p[j] = new P3(lw / 2 + sx * (v.X + ox), ld / 2 - sy * (v.Z + oz), sz * (v.Y + oy) + lift); }
            Both(p[0], p[1], p[2]);
        }
    }

    public void Build()
    {
        double h = b.H, t;
        switch (b.Shape)
        {
            case "slope":
                Floor(0, lw - 1, ld, h, lw, 0, h, 1, ld); Floor(1, 0, 0, 0, lw, ld, 0, lw, ld); Floor(3, lw - 1, 0, h, 0, ld, 0.3, lw - 1, ld);
                Wall(lw, 0, 0, lw, ld, h); Wall(lw, ld, 0, 0, ld, 0.3); Wall(lw, ld, 0, lw - 1, ld, h); Wall(0, ld, 0, 0, 0, 0.3); Wall(0, 0, 0, lw, 0, 0.3); Wall(lw - 1, 0, 0, lw, 0, h);
                Flat(new P3(lw - 1, 0, h), new P3(0, 0, 0.3), new P3(lw - 1, 0, 0.3)); Flat(new P3(lw - 1, ld, 0.3), new P3(0, ld, 0.3), new P3(lw - 1, ld, h));
                break;
            case "wedge":
                T(0, 0, ld, h, 0, 0, 0, 0, h, 0, ld, 1, 0, h, 1, ld); T(0, 0, ld, h, 0, 0, 1, 0, h, 1, ld, lw, ld, h, lw, 0);
                T(1, 0, 0, 0, 0, 0, 0, ld, 0, 0, ld, lw, ld, 0, lw, ld); T(1, 0, 0, 0, 0, 0, lw, ld, 0, lw, ld, 1, 0, 0, 1, 0);
                Wall(0, 0, 0, 1, 0, h); Wall(1, 0, 0, lw, ld, h); Wall(lw, ld, 0, 0, ld, h); Wall(0, ld, 0, 0, 0, h);
                break;
            case "spawnpoint":
                Floor(4, 0, ld, h, lw, 0, h, 1, 1); Floor(1, 0, 0, 0, lw, ld, 0, lw, ld); Sides(lw, ld, 0, h);
                break;
            case "arch":
                Floor(0, 0, ld, h, lw, 0, h, lw, ld); Floor(1, 0, 0, 0, lw, 1, 0, lw, 1); Floor(1, 0, ld - 1, 0, lw, ld, 0, lw, 1);
                Wall(0, 0, 0, lw, 0, h); Wall(lw, ld, 0, 0, ld, h); Wall(lw, 1, 0, 0, 1, 0.3); Wall(0, ld - 1, 0, lw, ld - 1, 0.3);
                Wall(0, 1, 0, 0, 0, h); Wall(0, ld, 0, 0, ld - 1, h); Wall(lw, 0, 0, lw, 1, h); Wall(lw, ld - 1, 0, lw, ld, h); Wall(0, ld, h - 0.3, 0, 0, h); Wall(lw, 0, h - 0.3, lw, ld, h);
                double z0 = Math.Min(0.3, h / 2), top = h - z0, r = (ld - 2) / 2;
                for (int i = 0; i < 16; i++)
                {
                    double a = i * Math.PI / 16, c = a + Math.PI / 16;
                    double y1 = ld / 2 - r * Math.Cos(a), z1 = z0 + (top - z0) * Math.Sin(a), y2 = ld / 2 - r * Math.Cos(c), z2 = z0 + (top - z0) * Math.Sin(c);
                    Both(new P3(0, y1, z1), new P3(lw, y1, z1), new P3(lw, y2, z2)); Both(new P3(0, y1, z1), new P3(lw, y2, z2), new P3(0, y2, z2));
                    foreach (double x in new[] { 0, lw }) { Both(new P3(x, y1, z1), new P3(x, y2, z2), new P3(x, y2, top)); Both(new P3(x, y1, z1), new P3(x, y2, top), new P3(x, y1, top)); }
                }
                break;
            case "corner": Floor(1, 0, 0, 0, lw, ld, 0, lw, ld); Mesh("corner", 0, -0.2, 0, lw / 2, ld / 2, h / 2, h / 2); break;
            case "corner_inv":
                t = h - 0.3;
                Floor(0, 0, ld, h, lw, 0, h, lw, ld); Floor(1, 0, 0, 0, 1, 1, 0, 1, 1);
                Wall(lw, 0, t, lw, ld, h); Wall(lw, ld, t, 0, ld, h); Wall(1, 0, t, lw, 0, h); Wall(0, ld, t, 0, 1, h); Wall(0, 0, 0, 1, 0, h); Wall(0, 1, 0, 0, 0, h);
                Flat(new P3(1, 0, t), new P3(1, 0, 0), new P3(lw, 0, t)); Flat(new P3(0, ld, t), new P3(0, 1, 0), new P3(0, 1, t)); Flat(new P3(0, ld, t), new P3(0, 1, 0), new P3(1, 1, 0));
                Flat(new P3(0, ld, t), new P3(1, 1, 0), new P3(1, ld, t)); Flat(new P3(1, 1, 0), new P3(1, 0, 0), new P3(lw, 0, t)); Flat(new P3(1, 1, 0), new P3(lw, 0, t), new P3(lw, 1, t));
                if (lw > 1 && ld > 1) Mesh("corner_inv", 1 / (lw - 1), 0, -1 / (ld - 1), (lw - 1) / 2, (ld - 1) / 2, t / 2, t / 2);
                break;
            case "dome": Mesh("dome", 0, 0, 0, 0.5, 0.5, 0.5, 0.5); break;
            case "bars":
                for (int i = 0; i < ld; i++)
                {
                    double m = -1 - (i - ld / 2) * 2;
                    Mesh("fence_bottom", 0, 0.3, m, 0.5, 0.5, 0.5, 0); Mesh("fence_top", 0, 0.3 + (h - 0.3) * 2, m, 0.5, 0.5, 0.5, 0); Mesh("fence_middle", 0, 0, m, 0.5, 0.5, h / 2, h / 2);
                }
                break;
            case "flag": Mesh("flag", 0, 0, 0, 0.5, 0.5, 0.5, 0.5); break;
            case "pole": Cyl(0, 0, 0, 1, 1, 0.3); Cyl(0.2, 0.2, 0.3, 0.8, 0.8, h - 0.3); Cyl(0.2, 0.2, h - 0.3, 0.8, 0.8, h); break;
            case "cylinder": Cyl(0, 0, 0.3, lw, ld, h); Cyl(0.1, 0.1, 0, lw - 0.1, ld - 0.1, 0.3); break;
            case "round":
                Floor(0, lw - 1, ld, h, lw, 0, h, 1, ld); Floor(0, 0, ld, h, lw - 1, ld - 1, h, lw - 1, 1); Floor(1, lw - 1, 0, 0, lw, ld, 0, 1, ld); Floor(1, 0, ld - 1, 0, lw - 1, ld, 0, lw - 1, 1);
                Wall(lw - 1, 0, 0, lw, 0, h); Wall(lw, 0, 0, lw, ld, h); Wall(lw, ld, 0, 0, ld, h); Wall(0, ld, 0, 0, ld - 1, h);
                double rx = lw - 1, ry = ld - 1;
                for (int i = 0; i < 6; i++)
                {
                    double a = Math.PI + i * Math.PI / 12, c = a + Math.PI / 12, ax = rx + rx * Math.Cos(a), ay = ry + ry * Math.Sin(a), bx = rx + rx * Math.Cos(c), by = ry + ry * Math.Sin(c);
                    Flat(new P3(ax, ay, 0), new P3(bx, by, 0), new P3(bx, by, h)); Flat(new P3(ax, ay, 0), new P3(bx, by, h), new P3(ax, ay, h));
                    Flat(new P3(rx, ry, h), new P3(ax, ay, h), new P3(bx, by, h)); Flat(new P3(rx, ry, 0), new P3(bx, by, 0), new P3(ax, ay, 0));
                }
                break;
            case "round_slope": Floor(1, 0, 0, 0, lw, ld, 0, lw, ld); Sides(lw, ld, 0, 0.3); Mesh("slope", 0, 0, 0, lw / 2, ld / 2, (h - 0.3) / 2, 0.3 + (h - 0.3) / 2); break;
            case "vent": for (int i = 0; i < lw; i++) Mesh("vent", (i - lw / 2) * 2 + 1, 0, 0, 0.5, ld / 2, 0.5, 0.15); break;
            default: Floor(0, 0, ld, h, lw, 0, h, lw, ld); Floor(1, 0, 0, 0, lw, ld, 0, lw, ld); Sides(lw, ld, 0, h); break;
        }
    }
}

public class Camera
{
    public P3 Target; public double Yaw = 55, Pitch = -27, Distance = 20, Fov = 45;
    // directions work like Workshop's camera
    public P3 Forward { get { double a = Yaw * Math.PI / 180, p = Pitch * Math.PI / 180; return new P3(Math.Cos(a) * Math.Cos(p), Math.Sin(a) * Math.Cos(p), Math.Sin(p)); } }
    public P3 Position { get { return Target - Forward * Distance; } }
    public P3 Right { get { double a = Yaw * Math.PI / 180; return new P3(-Math.Sin(a), Math.Cos(a), 0); } }
    public P3 Up { get { return Forward.Cross(Right); } }

    /// <summary>Move back until everything just fits. Small models are zoomed in on instead of
    /// standing right next to them, because the camera carries a light that washes out close bricks.</summary>
    public void Fit(Scene s, double aspect)
    {
        const double closest = 22;
        var pts = new List<P3>();
        foreach (var list in new[] { s.Solid, s.Clear }) foreach (Tri t in list) { pts.Add(t.A); pts.Add(t.B); pts.Add(t.C); }
        Target = (s.Min + s.Max) * 0.5; Fov = 45;
        for (int pass = 0; pass < 12; pass++)
        {
            double tv = Math.Tan(Fov * Math.PI / 360) * 0.86, th = tv * aspect;
            P3 f = Forward, r = Right, u = Up; double need = 1, x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9;
            foreach (P3 q in pts) { P3 p = q - Target; need = Math.Max(need, Math.Max(Math.Abs(p.Dot(r)) / th, Math.Abs(p.Dot(u)) / tv) - p.Dot(f)); }
            Distance = need;
            if (need < closest) { Fov = Math.Max(3, 2 * Math.Atan(Math.Tan(Fov * Math.PI / 360) * need / closest) * 180 / Math.PI); Distance = closest; }
            // center what is actually seen
            foreach (P3 q in pts)
            {
                P3 p = q - Target; double z = p.Dot(f) + Distance;
                x0 = Math.Min(x0, p.Dot(r) / z); x1 = Math.Max(x1, p.Dot(r) / z); y0 = Math.Min(y0, p.Dot(u) / z); y1 = Math.Max(y1, p.Dot(u) / z);
            }
            Target = Target + r * ((x0 + x1) / 2 * Distance) + u * ((y0 + y1) / 2 * Distance);
        }
        if (Position.Z < 1) Target.Z += 1 - Position.Z;
    }
}

public static class Renderer
{
    struct V { public double X, Y, Z, U, W, R, G, B; }           // view space, texture, lit colour
    class S { public V A, B, C; public double Alpha, Depth; public Texture Tex; public int Y0, Y1; }

    struct Lamp { public P3 Pos, Color; public double Range; }

    static V Lit(P3 p, P3 n, P3 color, double u, double v, List<Lamp> lamps, P3 ambient, P3 cam, P3 r, P3 up, P3 f)
    {
        double lr = ambient.X, lg = ambient.Y, lb = ambient.Z;
        foreach (Lamp l in lamps)
        {
            P3 d = l.Pos - p; double len = d.Length;
            if (len > l.Range || len < 1e-6) continue;
            double k = n.Dot(d) / len;
            if (k <= 0) continue;
            k *= l.Range / (8 * len);    // how GameMaker's point lights fade
            lr += k * l.Color.X; lg += k * l.Color.Y; lb += k * l.Color.Z;
        }
        P3 q = p - cam;
        return new V { X = q.Dot(r), Y = q.Dot(up), Z = q.Dot(f), U = u, W = v, R = Math.Min(1, lr * color.X), G = Math.Min(1, lg * color.Y), B = Math.Min(1, lb * color.Z) };
    }

    static V Mix(V a, V b, double t)
    {
        return new V { X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t, Z = a.Z + (b.Z - a.Z) * t, U = a.U + (b.U - a.U) * t, W = a.W + (b.W - a.W) * t, R = a.R + (b.R - a.R) * t, G = a.G + (b.G - a.G) * t, B = a.B + (b.B - a.B) * t };
    }

    public static Bitmap Draw(Scene scene, Camera camera, Assets assets, int width, int height, int smooth, string background)
    {
        int w = width * smooth, h = height * smooth;
        P3 cam = camera.Position, f = camera.Forward, r = camera.Right, up = camera.Up;
        double focal = h / 2.0 / Math.Tan(camera.Fov * Math.PI / 360), e = scene.BaseSize / 2; P3 white = new P3(1, 1, 1);

        var lamps = new List<Lamp> { new Lamp { Pos = cam, Color = white, Range = 256 } };
        foreach (int i in new[] { -1, 1 }) foreach (int j in new[] { -1, 1 }) lamps.Add(new Lamp { Pos = new P3(i * e, j * e, 80), Color = white, Range = scene.Sun });
        foreach (Brick b in scene.Bricks)
            if (b.LightRange > 0 && lamps.Count < 40) lamps.Add(new Lamp { Pos = new P3(b.X + b.W / 2, b.Y + b.D / 2, b.Z + b.H / 2), Color = b.LightColor, Range = b.LightRange });

        var solid = new List<Tri>(scene.Solid); var clear = new List<Tri>(scene.Clear);
        if (background == "studio")
        {
            // a hair lower than in the studio, so the underside of a brick can't flicker through it
            const double low = -0.01;
            double g = Math.Floor(e), n = scene.BaseSize; P3 a = new P3(g, -g, low), b = new P3(-g, g, low), z = new P3(0, 0, 1);
            var list = scene.GroundAlpha < 1 ? clear : solid;
            list.Add(new Tri { A = a, B = new P3(a.X, b.Y, low), C = b, N = z, Bv = n, Cu = n, Cv = n, Color = scene.Ground, Alpha = scene.GroundAlpha, Tex = assets.Stud });
            list.Add(new Tri { A = a, B = b, C = new P3(b.X, a.Y, low), N = z, Bu = n, Bv = n, Cu = n, Color = scene.Ground, Alpha = scene.GroundAlpha, Tex = assets.Stud });
        }

        Func<List<Tri>, List<S>> prepare = tris =>
        {
            var o = new List<S>();
            foreach (Tri t in tris)
            {
                if (t.N.Dot(t.A - cam) >= 0) continue;           // seen from behind
                V[] p = { Lit(t.A, t.N, t.Color, t.Au, t.Av, lamps, scene.Ambient, cam, r, up, f), Lit(t.B, t.N, t.Color, t.Bu, t.Bv, lamps, scene.Ambient, cam, r, up, f), Lit(t.C, t.N, t.Color, t.Cu, t.Cv, lamps, scene.Ambient, cam, r, up, f) };
                const double near = 0.2; var poly = new List<V>();
                for (int i = 0; i < 3; i++)
                {
                    V a = p[i], b = p[(i + 1) % 3];
                    if (a.Z >= near) poly.Add(a);
                    if ((a.Z >= near) != (b.Z >= near)) poly.Add(Mix(a, b, (near - a.Z) / (b.Z - a.Z)));
                }
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    var s = new S { A = Project(poly[0], w, h, focal), B = Project(poly[i], w, h, focal), C = Project(poly[i + 1], w, h, focal), Alpha = t.Alpha, Tex = t.Tex, Depth = (poly[0].Z + poly[i].Z + poly[i + 1].Z) / 3 };
                    s.Y0 = (int)Math.Max(0, Math.Floor(Math.Min(s.A.Y, Math.Min(s.B.Y, s.C.Y)))); s.Y1 = (int)Math.Min(h - 1, Math.Ceiling(Math.Max(s.A.Y, Math.Max(s.B.Y, s.C.Y))));
                    if (s.Y0 <= s.Y1) o.Add(s);
                }
            }
            return o;
        };
        List<S> first = prepare(solid), second = prepare(clear);
        second.Sort((a, b) => b.Depth.CompareTo(a.Depth));

        double br = 0, bg = 0, bb = 0, ba = 1;
        if (background == "studio" || background == "sky") { br = scene.Sky.X; bg = scene.Sky.Y; bb = scene.Sky.Z; }
        else if (background == "dark") br = bg = bb = 0x28 / 255.0;
        else ba = 0;
        var px = new float[w * h * 4]; var depth = new double[w * h];
        int bands = Math.Max(1, Math.Min(h, Environment.ProcessorCount * 4));
        Parallel.For(0, bands, k =>
        {
            int y0 = (int)((long)h * k / bands), y1 = (int)((long)h * (k + 1) / bands) - 1;
            for (int i = y0 * w; i < (y1 + 1) * w; i++) { px[i * 4] = (float)(br * ba); px[i * 4 + 1] = (float)(bg * ba); px[i * 4 + 2] = (float)(bb * ba); px[i * 4 + 3] = (float)ba; }
            foreach (S s in first) if (s.Y0 <= y1 && s.Y1 >= y0) Fill(s, px, depth, w, Math.Max(y0, s.Y0), Math.Min(y1, s.Y1), true);
            foreach (S s in second) if (s.Y0 <= y1 && s.Y1 >= y0) Fill(s, px, depth, w, Math.Max(y0, s.Y0), Math.Min(y1, s.Y1), false);
        });

        // average the extra pixels away
        var bytes = new byte[width * height * 4]; double inv = 1.0 / (smooth * smooth);
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                double cr = 0, cg = 0, cb = 0, ca = 0;
                for (int j = 0; j < smooth; j++) for (int i = 0; i < smooth; i++) { int o = ((y * smooth + j) * w + x * smooth + i) * 4; cr += px[o]; cg += px[o + 1]; cb += px[o + 2]; ca += px[o + 3]; }
                int q = (y * width + x) * 4; if (ca > 0) { bytes[q] = Byte(cb / ca); bytes[q + 1] = Byte(cg / ca); bytes[q + 2] = Byte(cr / ca); }
                bytes[q + 3] = Byte(ca * inv);
            }
        });
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        BitmapData d2 = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(bytes, 0, d2.Scan0, bytes.Length); bmp.UnlockBits(d2);
        return bmp;
    }

    static byte Byte(double d) { return (byte)Math.Max(0, Math.Min(255, Math.Round(d * 255))); }

    // after this Z holds 1/z and the rest is divided by z, so it can be blended straight across the screen
    static V Project(V v, int w, int h, double focal)
    {
        double k = 1 / v.Z;
        return new V { X = w / 2.0 + v.X * k * focal, Y = h / 2.0 - v.Y * k * focal, Z = k, U = v.U * k, W = v.W * k, R = v.R * k, G = v.G * k, B = v.B * k };
    }

    static void Fill(S s, float[] px, double[] depth, int w, int y0, int y1, bool solid)
    {
        V a = s.A, b = s.B, c = s.C;
        double area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (Math.Abs(area) < 1e-9) return;
        double q = 1 / area, bdx = (c.Y - a.Y) * q, bdy = -(c.X - a.X) * q, cdx = -(b.Y - a.Y) * q, cdy = (b.X - a.X) * q;
        double zx = bdx * (b.Z - a.Z) + cdx * (c.Z - a.Z), zy = bdy * (b.Z - a.Z) + cdy * (c.Z - a.Z);
        double ux = bdx * (b.U - a.U) + cdx * (c.U - a.U), uy = bdy * (b.U - a.U) + cdy * (c.U - a.U), vx = bdx * (b.W - a.W) + cdx * (c.W - a.W), vy = bdy * (b.W - a.W) + cdy * (c.W - a.W);
        int x0 = (int)Math.Max(0, Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)))), x1 = (int)Math.Min(w - 1, Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        for (int y = y0; y <= y1; y++)
        {
            bool inside = false; double py = y + 0.5 - a.Y;
            for (int x = x0; x <= x1; x++)
            {
                double dx = x + 0.5 - a.X, wb = dx * bdx + py * bdy, wc = dx * cdx + py * cdy, wa = 1 - wb - wc;
                if (wa < 0 || wb < 0 || wc < 0) { if (inside) break; continue; }
                inside = true;
                double z = a.Z * wa + b.Z * wb + c.Z * wc; int o = y * w + x;
                if (z <= depth[o]) continue;
                double k = 1 / z, r = (a.R * wa + b.R * wb + c.R * wc) * k, g = (a.G * wa + b.G * wb + c.G * wc) * k, l = (a.B * wa + b.B * wb + c.B * wc) * k;
                if (s.Tex != null)
                {
                    double u = (a.U * wa + b.U * wb + c.U * wc) * k, v = (a.W * wa + b.W * wb + c.W * wc) * k, tr, tg, tb;
                    double ax = (ux - u * zx) * k, ay = (uy - u * zy) * k, bx = (vx - v * zx) * k, by = (vy - v * zy) * k;
                    s.Tex.Sample(u, v, Math.Sqrt(Math.Max(ax * ax + bx * bx, ay * ay + by * by)) * 0.7, out tr, out tg, out tb);
                    r *= tr; g *= tg; l *= tb;
                }
                o *= 4; double t = solid ? 1 : s.Alpha;
                if (solid) depth[o / 4] = z;
                px[o] = (float)(px[o] * (1 - t) + r * t); px[o + 1] = (float)(px[o + 1] * (1 - t) + g * t); px[o + 2] = (float)(px[o + 2] * (1 - t) + l * t); px[o + 3] = (float)(px[o + 3] * (1 - t) + t);
            }
        }
    }
}

public static class Pictures
{
    public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
    public static readonly string Toolbox = Path.GetFullPath(Path.Combine(Home, "..", "Toolbox"));
    static Assets assets;
    public static Assets Art { get { return assets ?? (assets = new Assets(Path.Combine(Home, "assets"))); } }

    public static bool IsModel(string file) { return Path.GetFullPath(file).StartsWith(Toolbox + "\\", StringComparison.OrdinalIgnoreCase); }

    public static void Make(string file, string picture, int w, int h, string background)
    {
        var scene = new Scene(file, Art, IsModel(file)); var cam = new Camera(); cam.Fit(scene, (double)w / h);
        using (Bitmap b = Renderer.Draw(scene, cam, Art, w, h, Math.Max(w, h) > 1000 ? 3 : 4, background)) Save(b, picture);
    }
    public static void Save(Bitmap b, string file)
    {
        // Workshop reads plain pictures best, so only keep see-through when it is used
        ImageFormat f = file.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png;
        if (b.GetPixel(0, 0).A < 255 && f == ImageFormat.Png) { b.Save(file, f); return; }
        using (Bitmap plain = b.Clone(new Rectangle(0, 0, b.Width, b.Height), PixelFormat.Format24bppRgb)) plain.Save(file, f);
    }
    public static int MakeToolbox(bool onlyMissing, List<string> problems)
    {
        int n = 0;
        foreach (string f in Directory.GetFiles(Toolbox, "*.brk", SearchOption.AllDirectories))
        {
            string p = Path.ChangeExtension(f, ".png");
            if (onlyMissing && File.Exists(p)) continue;
            try { Make(f, p, 80, 80, "studio"); n++; } catch (Exception e) { problems.Add(Path.GetFileName(f) + ": " + e.Message); }
        }
        return n;
    }
}

class View : Control { public View() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); } }

public class MainForm : Form
{
    static readonly Color Blue = Color.FromArgb(41, 81, 106), Dark = Color.FromArgb(40, 40, 40);
    readonly View view = new View { Dock = DockStyle.Fill, BackColor = Dark, AllowDrop = true };
    readonly ComboBox back = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 }, size = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Label info = new Label { AutoSize = true, ForeColor = Color.White, Margin = new Padding(12, 9, 0, 0) };
    readonly Timer settle = new Timer { Interval = 180 };
    static readonly string[] Backs = { "studio", "sky", "dark", "clear" };
    static readonly Size[] Sizes = { new Size(80, 80), new Size(512, 512), new Size(1280, 720), new Size(1920, 1080) };
    Scene scene; Camera cam = new Camera(); Bitmap shown; string file; Point last;

    public MainForm(string open)
    {
        Text = "Briksy Preview Maker"; ClientSize = new Size(1160, 720); MinimumSize = new Size(700, 420); BackColor = Blue; Font = new Font("Segoe UI", 9.5f); StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 6, 6, 0), BackColor = Blue, WrapContents = false };
        bar.Controls.Add(Btn("Open...", 80, Color.FromArgb(3, 169, 244), (s, e) => Open()));
        bar.Controls.Add(Btn("Save picture...", 120, Color.FromArgb(243, 183, 0), (s, e) => SavePicture()));
        back.Items.AddRange(new object[] { "Studio", "Sky only", "Dark", "See-through" }); back.SelectedIndex = 0; back.Margin = new Padding(12, 5, 3, 3);
        size.Items.AddRange(new object[] { "80 x 80 (toolbox)", "512 x 512", "1280 x 720", "1920 x 1080" }); size.SelectedIndex = 2; size.Margin = new Padding(3, 5, 3, 3);
        back.SelectedIndexChanged += (s, e) => Redraw(true); size.SelectedIndexChanged += (s, e) => { Fit(); Redraw(true); };
        bar.Controls.Add(back); bar.Controls.Add(size);
        bar.Controls.Add(Btn("Reset view", 90, Color.FromArgb(237, 237, 237), (s, e) => { cam = new Camera(); Fit(); Redraw(true); }));
        bar.Controls.Add(Btn("Toolbox pictures...", 140, Color.FromArgb(237, 237, 237), (s, e) => ToolboxPictures()));
        bar.Controls.Add(info);
        Controls.Add(view); Controls.Add(bar);

        view.Paint += PaintView; view.Resize += (s, e) => Redraw(false); view.MouseDown += (s, e) => { last = e.Location; view.Focus(); };
        view.MouseMove += Drag; view.MouseWheel += (s, e) => { cam.Distance = Math.Max(1, cam.Distance * Math.Pow(0.9, e.Delta / 120.0)); Redraw(false); };
        DragEventHandler over = (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
        view.DragEnter += over; view.DragDrop += (s, e) => OpenModel(((string[])e.Data.GetData(DataFormats.FileDrop))[0]);
        settle.Tick += (s, e) => { settle.Stop(); Redraw(true); };
        info.Text = "Drag to turn, right-drag to move, scroll to zoom";
        if (open != null) Shown += (s, e) => OpenModel(open);
    }

    Button Btn(string text, int w, Color c, EventHandler click)
    {
        var b = new Button { Text = text, Width = w, Height = 32, BackColor = c, FlatStyle = FlatStyle.Flat, ForeColor = c.R > 230 && c.B > 230 ? Color.Black : Color.White };
        b.FlatAppearance.BorderColor = Dark; b.Click += click; return b;
    }

    Size Out { get { return Sizes[size.SelectedIndex]; } }
    void Fit() { if (scene != null) cam.Fit(scene, (double)Out.Width / Out.Height); }

    void Open()
    {
        using (var d = new OpenFileDialog { Filter = "Maps and models (*.brk)|*.brk", InitialDirectory = Directory.Exists(Pictures.Toolbox) ? Pictures.Toolbox : Pictures.Home })
            if (d.ShowDialog(this) == DialogResult.OK) OpenModel(d.FileName);
    }
    void OpenModel(string f)
    {
        try { scene = new Scene(f, Pictures.Art, Pictures.IsModel(f)); file = f; cam = new Camera(); Fit(); Text = Path.GetFileNameWithoutExtension(f) + " - Briksy Preview Maker"; Redraw(true); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Can't open this file", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    Rectangle Frame()
    {
        double k = Math.Min((view.Width - 16.0) / Out.Width, (view.Height - 16.0) / Out.Height); int w = Math.Max(8, (int)(Out.Width * k)), h = Math.Max(8, (int)(Out.Height * k));
        return new Rectangle((view.Width - w) / 2, (view.Height - h) / 2, w, h);
    }
    void Redraw(bool sharp)
    {
        if (scene == null || view.Width < 40 || view.Height < 40) return;
        Rectangle r = Frame(); Bitmap old = shown;
        int div = sharp ? 1 : 2; shown = Renderer.Draw(scene, cam, Pictures.Art, Math.Max(4, r.Width / div), Math.Max(4, r.Height / div), sharp ? 2 : 1, Backs[back.SelectedIndex]);
        if (old != null) old.Dispose();
        view.Invalidate(); settle.Stop(); if (!sharp) settle.Start();
    }
    void PaintView(object s, PaintEventArgs e)
    {
        if (shown == null)
        {
            TextRenderer.DrawText(e.Graphics, "Open a map or model, or drag a .brk file here", Font, view.ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); return;
        }
        Rectangle r = Frame();
        if (Backs[back.SelectedIndex] == "clear") using (var b = new HatchBrush(HatchStyle.LargeCheckerBoard, Color.Gray, Color.DarkGray)) e.Graphics.FillRectangle(b, r);
        e.Graphics.InterpolationMode = InterpolationMode.Bilinear; e.Graphics.PixelOffsetMode = PixelOffsetMode.Half; e.Graphics.DrawImage(shown, r);
    }
    void Drag(object s, MouseEventArgs e)
    {
        if (scene == null || e.Button == MouseButtons.None) return;
        double dx = e.X - last.X, dy = e.Y - last.Y; last = e.Location;
        if (e.Button == MouseButtons.Left) { cam.Yaw += dx * 0.4; cam.Pitch = Math.Max(-89, Math.Min(30, cam.Pitch - dy * 0.4)); }
        else { double k = cam.Distance * 2 * Math.Tan(cam.Fov * Math.PI / 360) / Frame().Height; cam.Target = cam.Target - cam.Right * (dx * k) + cam.Up * (dy * k); }
        Redraw(false);
    }
    void SavePicture()
    {
        if (scene == null) { Open(); return; }
        using (var d = new SaveFileDialog { Filter = "PNG picture|*.png|JPG picture|*.jpg", FileName = Path.GetFileNameWithoutExtension(file) + ".png", InitialDirectory = Path.GetDirectoryName(file) })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Cursor = Cursors.WaitCursor;
                using (Bitmap b = Renderer.Draw(scene, cam, Pictures.Art, Out.Width, Out.Height, Out.Width > 1000 ? 3 : 4, Backs[back.SelectedIndex])) Pictures.Save(b, d.FileName);
                info.Text = "Saved " + Path.GetFileName(d.FileName);
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, "Couldn't save", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { Cursor = Cursors.Default; }
        }
    }
    void ToolboxPictures()
    {
        if (!Directory.Exists(Pictures.Toolbox)) { MessageBox.Show(this, "The Toolbox folder wasn't found next to the PreviewMaker folder."); return; }
        DialogResult a = MessageBox.Show(this, "Make new pictures for every toolbox model?\n\nYes: replace all of them\nNo: only models without a picture", "Toolbox pictures", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (a == DialogResult.Cancel) return;
        var bad = new List<string>(); Cursor = Cursors.WaitCursor; int n = Pictures.MakeToolbox(a == DialogResult.No, bad); Cursor = Cursors.Default;
        info.Text = "Made " + n + " toolbox pictures";
        if (bad.Count > 0) MessageBox.Show(this, string.Join("\n", bad.ToArray()), "Some models were skipped");
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // Workshop runs: Preview Maker.exe --model "folder\name.brk"
            // Read from the raw command line, because GameMaker may not put quotes around the
            // program's own path, and a path with spaces would then arrive in pieces.
            const string mark = " --model "; string line = Environment.CommandLine; int at = line.IndexOf(mark, StringComparison.Ordinal);
            if (at >= 0)
            {
                string model = line.Substring(at + mark.Length).Trim().Trim('"');
                Pictures.Make(model, Path.ChangeExtension(model, ".png"), 80, 80, "studio"); return 0;
            }
            if (args.Length > 0 && args[0] == "--toolbox")
            {
                var bad = new List<string>(); Pictures.MakeToolbox(args.Length > 1 && args[1] == "--missing", bad); return bad.Count == 0 ? 0 : 2;
            }
            if (args.Length >= 2)
            {
                int w = args.Length >= 4 ? int.Parse(args[2]) : 1280, h = args.Length >= 4 ? int.Parse(args[3]) : 720;
                Pictures.Make(args[0], args[1], w, h, args.Length >= 5 ? args[4] : "studio"); return 0;
            }
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(args.Length == 1 ? args[0] : null));
        return 0;
    }
}

using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinForge.UI;

/// <summary>Disco de policarbonato com reflexos angulares sobre as trilhas da mídia.</summary>
public sealed class OpticalDisc : FrameworkElement
{
    private const int WidthDip = 440, HeightDip = 262, Scale = 3;
    private const float Radius = 217, Hole = .125f;
    private static readonly Lazy<BitmapSource> Surface = new(DrawSurface);

    public OpticalDisc()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawImage(Surface.Value, new Rect(RenderSize));

    // A luz muda de cor conforme o ângulo de incidência nas trilhas do disco.
    // Os valores entre picos são interpolados uma única vez, sem texturas externas.
    private static Vector3[] Spectrum()
    {
        (float Angle, int Rgb)[] light =
        [
            (-180, 0x5CA7F6), (-168, 0x3B63BD), (-156, 0x15376D),
            (-144, 0x0B1F4E), (-138, 0x103587), (-131, 0x638AE1),
            (-125, 0xC4EEFF), (-119, 0x64B3FF), (-110, 0x265DBA),
            (-99, 0x13378B), (-85, 0x213A81), (-76, 0x4F54C3),
            (-71, 0x9992FF), (-66, 0xFFB3E3), (-62, 0xFFE8BE),
            (-57, 0x9AFFF1), (-51, 0x48CAFF), (-42, 0x327FE8),
            (-29, 0x1A3887), (-14, 0x0F2559), (1, 0x172665),
            (16, 0x4A62B8), (29, 0xCEDCFF), (35, 0x9DD8FF),
            (45, 0x3A83E6), (60, 0x275AB1), (76, 0x17307E),
            (94, 0x192866), (104, 0x3E50B8), (110, 0x997CF3),
            (119, 0xF6AFDE), (124, 0xFFE0B5), (131, 0x97F4FF),
            (138, 0x4BBFFF), (147, 0x3275D4), (157, 0x183C91),
            (170, 0x2455AF), (180, 0x5CA7F6)
        ];
        var map = new Vector3[4096];
        for (int i = 0, p = 0; i < map.Length; i++)
        {
            float angle = 360f * i / map.Length - 180;
            while (angle > light[p + 1].Angle) p++;
            float t = (angle - light[p].Angle) / (light[p + 1].Angle - light[p].Angle);
            map[i] = Vector3.Lerp(ColorAt(light[p].Rgb), ColorAt(light[p + 1].Rgb), t * t * (3 - 2 * t));
        }
        return map;

        static Vector3 ColorAt(int rgb) => new(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
    }

    private static BitmapSource DrawSurface()
    {
        const int width = WidthDip * Scale, height = HeightDip * Scale;
        const float tilt = .55f;
        const float thickness = 6 / (Radius * tilt);
        var light = Spectrum();
        var pixels = new byte[width * height * 4];

        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
        {
            float dy = ((y + .5f) / Scale - 120f) / Radius;
            for (int x = 0; x < width; x++)
            {
                // Projeção inversa das duas faces para o plano do disco.
                float u = ((x + .5f) / Scale - 220) / Radius;
                float v = dy / tilt;
                float r = MathF.Sqrt(u * u + v * v) / (1 + .065f * v);
                if (r > 1.04f || r < Hole - .04f) continue;
                float w = v - thickness;
                float back = MathF.Sqrt(u * u + w * w) / (1 + .065f * w);
                float coverage = MathF.Min(1 - MathF.Min(r, back), MathF.Max(r, back) - Hole);
                if (coverage < -.001f) continue;

                float angle = MathF.Atan2(v, u);
                float reflected = .5f + angle / MathF.Tau;
                float falloff = 1 - r;
                var metal = light[(int)((reflected + .038f * falloff) * light.Length) & (light.Length - 1)];
                float view = MathF.Cos(3 * angle + 1);
                float brightness = .54f + .44f * view;
                float opacity = 1;
                Vector3 color;
                if (r > 1 || r < Hole)
                {
                    float depth = Math.Clamp((r - (r > 1 ? 1 : Hole)) / MathF.Max(.0001f, MathF.Abs(r - back)), -1, 1);
                    float edge = .1f + .35f * brightness + .7f * Band(MathF.Abs(depth), .75f, .09f);
                    color = new Vector3(8, 22, 63) + metal * edge;
                    opacity = .95f;
                }
                else if (r > .976f || r < .37f)
                {
                    // Bordas polidas e anéis de prensagem transparentes.
                    float shine = .21f + .82f * brightness;
                    var glass = new Vector3(35, 73, 130) + metal * .45f;
                    if (r < .247f)
                    {
                        color = glass * shine + new Vector3(30, 30, 45) * Band(r, .20f, .026f);
                        opacity = .25f + .35f * brightness;
                        float rim = MathF.Max(Band(r, .13f, .003f), Band(r, .234f, .004f));
                        opacity += .7f * rim;
                        color += new Vector3(142, 152, 181) * rim;
                        color += new Vector3(36, 42, 76) * Band(back, .234f, .005f);
                        if (r is > .142f and < .148f or > .238f) color *= .44f;
                    }
                    else
                    {
                        color = Vector3.Lerp(glass, new Vector3(218, 219, 252), .23f) * shine;
                        if (r is < .254f or > .28f and < .285f or > .343f and < .351f or > .984f and < .991f)
                            color *= .32f;
                        if (r is > .291f and < .341f) color = metal * .44f + new Vector3(7, 19, 44);
                        float ring = Band(r, .264f, .007f) + Band(r, .347f, .002f)
                            + Band(r, .365f, .003f) + Band(r, .98f, .003f) + Band(r, .996f, .004f);
                        color += new Vector3(132, 179, 208) * (ring * (.47f + brightness));
                    }
                }
                else
                {
                    // Faixas de difração com curvatura e reflexos sobre o alumínio.
                    var sheen = light[(int)((reflected - .042f * falloff - .024f) * light.Length) & (light.Length - 1)];
                    color = Vector3.Lerp(metal, sheen, .09f + .32f * falloff);
                    float grooves = .045f * MathF.Sin(r * 1070) + .025f * MathF.Sin(r * 742)
                        + .02f * MathF.Sin(r * 312) + .018f * MathF.Cos(r * 123);
                    color *= .96f + grooves + .09f * view;
                    float beams = Band(angle, -2.276f - falloff * .22f, .031f)
                        + Band(angle, .54f - falloff * .36f, .065f);
                    color += new Vector3(68, 68, 75) * beams;
                    color += new Vector3(42, 45, 63) * Band(angle, -1.967f + falloff * .17f, .032f);
                    color += new Vector3(58, 53, 65) * Band(r, .39f, .022f);
                    color += new Vector3(50, 53, 65) * Band(r, .965f, .015f);
                    if (r is > .387f and < .391f or > .956f and < .96f) color *= .8f;
                }

                int pixel = (y * width + x) * 4;
                color = Vector3.Clamp(color, Vector3.Zero, new Vector3(255));
                pixels[pixel] = (byte)color.Z;
                pixels[pixel + 1] = (byte)color.Y;
                pixels[pixel + 2] = (byte)color.X;
                pixels[pixel + 3] = (byte)(255 * MathF.Min(1, opacity) * Math.Clamp(.5f + 500 * coverage, 0, 1));
            }
        });
        var result = BitmapSource.Create(width, height, 96 * Scale, 96 * Scale, PixelFormats.Bgra32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    private static float Band(float value, float center, float spread)
    {
        float t = (value - center) / spread;
        return 1 / (1 + t * t);
    }
}

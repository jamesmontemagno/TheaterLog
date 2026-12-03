namespace TheaterLog.App.Design;

/// <summary>
/// The tiled night sky behind Retro Web pages. Stars sit at fixed fractional positions so the sky is identical on every
/// page and only redraws when the page is resized.
/// </summary>
public sealed class Starfield : GraphicsView
{
    public Starfield()
    {
        Drawable = new Sky();
        InputTransparent = true;
        BackgroundColor = Colors.Transparent;
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    private sealed class Sky : IDrawable
    {
        private static readonly Color[] Tints =
            [Colors.White, Colors.White, Color.FromArgb("#FFFF99"), Color.FromArgb("#99FFFF"), Color.FromArgb("#FFB3FF")];

        // Roughly one star per 48×48 dp tile, scattered deterministically within each tile.
        private const float Tile = 48;

        public void Draw(ICanvas canvas, RectF bounds)
        {
            for (var y = 0f; y < bounds.Height; y += Tile)
            {
                for (var x = 0f; x < bounds.Width; x += Tile)
                {
                    var seed = Hash((int)(x / Tile), (int)(y / Tile));
                    if ((seed & 3) == 0) continue;
                    var px = bounds.X + x + (seed >> 4 & 0xFF) / 255f * Tile;
                    var py = bounds.Y + y + (seed >> 12 & 0xFF) / 255f * Tile;
                    var bright = (seed >> 20 & 15) == 0;
                    canvas.FillColor = Tints[(int)((uint)seed >> 24) % Tints.Length].WithAlpha(bright ? 0.95f : 0.45f);
                    if (bright)
                    {
                        // A four-point twinkle for the occasional bright star.
                        canvas.FillRectangle(px - 3, py - 0.5f, 7, 1.5f);
                        canvas.FillRectangle(px - 0.5f, py - 3, 1.5f, 7);
                    }
                    else
                    {
                        canvas.FillRectangle(px, py, 1.5f, 1.5f);
                    }
                }
            }
        }

        private static int Hash(int x, int y)
        {
            unchecked
            {
                var h = x * 374761393 + y * 668265263;
                h = (h ^ (h >> 13)) * 1274126177;
                return h ^ (h >> 16);
            }
        }
    }
}

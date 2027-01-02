using ManaCore.Imaging;
using ManaGeoTools.Code.Geo;
using ManaGeoTools.Code.GeoTiff.Terrarium;

namespace ManaGeoTools.Code.Planet
{
    /// <summary>
    /// Pictures of facts rather than colours, for painted_earth.wgsl to colour as it draws (<see cref="PlanetPaintComponent"/>):
    /// red the height (<see cref="PackHeight"/>), green and blue the way the ground faces (east and south, exaggerated),
    /// alpha the share that is land. Each is smooth, so the GPU's filtering and mips stay right. Made from Terrarium's
    /// heights and Natural Earth's oceans and lakes, which are on disk already or fetched by the same code as the terrain.
    /// The colour channels are stored as sRGB because a mesh's picture is sampled as that: the shader reads them back linear.
    /// </summary>
    public static class PlanetFacts
    {
        /// <summary>A picture's file name ends so; a patch wearing one is drawn by the painting shader.</summary>
        public const string Extension = ".facts.png";

        // Bumped when what a picture holds changes, so saved ones are made again.
        public const int Version = 1;

        /// <summary>The height packed as 1, metres either side of the sea.</summary>
        public const float HeightRange = 11_000.0f;

        // How much steeper the ground is drawn than it is: seen from space real slopes are all but flat.
        private const float TileRelief = 9.0f;
        private const float WholeRelief = 26.0f;
        private const float TileSmoothing = 0.7f;
        private const int WholeZoom = 5;
        private const int MaxTileZoom = 8;
        private const int MaxHeightTiles = 64;
        // Each pixel's land is counted over this many samples a side, so coasts are smooth.
        private const int CoastSamples = 3;
        private const float EarthMetresPerDegree = 111_195.0f;
        // Mercator heights stop short of the poles; the last degrees take their row's average.
        private const float PoleFrom = 80.0f;
        private const float PoleTo = 85.0f;

        private static readonly byte[] Stored = BuildStored();

        public static bool IsFacts(string? path) => path != null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

        /// <summary>A height as 0..1 with the sea at a half: square-rooted, so the lowlands and shallows keep the finest steps.</summary>
        public static float PackHeight(float metres)
        {
            var share = MathF.Sqrt(MathF.Min(1.0f, MathF.Abs(metres) / HeightRange));
            return 0.5f + 0.5f * MathF.CopySign(share, metres);
        }

        public static float UnpackHeight(float packed)
        {
            var share = packed * 2.0f - 1.0f;
            return share * MathF.Abs(share) * HeightRange;
        }

        /// <summary>The whole planet, <paramref name="width"/> x half that.</summary>
        public static Task<ManaImage> BuildWholeAsync(int width, CancellationToken cancellation)
        {
            return BuildAsync(-180.0f, 180.0f, -90.0f, 90.0f, width, width / 2, WholeZoom, WholeRelief, 0.0f, cancellation);
        }

        /// <summary>One sharper picture's stretch of ground.</summary>
        public static Task<ManaImage> BuildTileAsync(PlanetImageryTileSpec spec, CancellationToken cancellation)
        {
            var (west, east) = ((float)spec.Area.MinLongitude, (float)spec.Area.MaxLongitude);
            var (south, north) = ((float)spec.Area.MinLatitude, (float)spec.Area.MaxLatitude);
            var zoom = SlippyMapMath.PickZoom(west, east, south, north, MaxHeightTiles, MaxTileZoom) ?? WholeZoom;
            return BuildAsync(west, east, south, north, spec.Width, spec.Height, zoom, TileRelief, TileSmoothing, cancellation);
        }

        private static async Task<ManaImage> BuildAsync(float west, float east, float south, float north, int width, int height,
            int zoom, float relief, float smoothing, CancellationToken cancellation)
        {
            var keys = SlippyMapMath.EnumerateTiles(west, east, south, north, zoom).Select(tile => new TerrariumTileKey(zoom, tile.X, tile.Y)).ToList();
            var tiles = await PlanetTileStream.Shared.FetchAsync(keys).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (tiles.Count < keys.Count)
            {
                throw new IOException($"{keys.Count - tiles.Count} of {keys.Count} height tiles did not come");
            }
            var heights = SampleHeights(tiles, zoom, west, east, south, north, width, height);
            if (smoothing > 0.0f)
            {
                heights = Smooth(heights, width, height, smoothing);
            }
            var land = LandShare(GeoWaterMask.Shared, west, east, south, north, width, height);
            return Pack(heights, land, width, height, south, north, (east - west) / width, relief);
        }

        // Row 0 is the north, as pictures are; between the heights' own samples it is a straight blend.
        private static float[] SampleHeights(List<TerrariumHeightTile> tiles, int zoom, float west, float east, float south, float north, int width, int height)
        {
            const int size = TerrariumHeightTile.TileSize;
            var byKey = tiles.ToDictionary(tile => (tile.TileX, tile.TileY), tile => tile.HeightData);
            var minX = tiles.Min(tile => tile.TileX) * size;
            var maxX = (tiles.Max(tile => tile.TileX) + 1) * size - 1;
            var minY = tiles.Min(tile => tile.TileY) * size;
            var maxY = (tiles.Max(tile => tile.TileY) + 1) * size - 1;
            var world = (1 << zoom) * size;
            var wraps = maxX - minX + 1 == world;
            // One flat grid of every tile: looked up four times a pixel.
            var columns = maxX - minX + 1;
            var grid = new float[columns * (maxY - minY + 1)];
            foreach (var ((tileX, tileY), data) in byKey)
            {
                for (var row = 0; row < size; row++)
                {
                    data.Span.Slice(row * size, size).CopyTo(grid.AsSpan((tileY * size - minY + row) * columns + tileX * size - minX));
                }
            }

            var heights = new float[width * height];
            Parallel.For(0, height, y =>
            {
                var latitude = north - (y + 0.5f) / height * (north - south);
                var py = (float)(SlippyMapMath.LatLongToTileCoords(west, latitude, zoom).Y * size - 0.5 - minY);
                var y0 = (int)MathF.Floor(py);
                var fy = py - y0;
                var rowA = Math.Clamp(y0, 0, maxY - minY) * columns;
                var rowB = Math.Clamp(y0 + 1, 0, maxY - minY) * columns;
                var sum = 0.0f;
                for (var x = 0; x < width; x++)
                {
                    var longitude = west + (x + 0.5) / width * (east - west);
                    var px = (longitude + 180.0) / 360.0 * world - 0.5 - minX;
                    var x0 = (int)Math.Floor(px);
                    var fx = (float)(px - x0);
                    int a, b;
                    if (wraps)
                    {
                        a = (x0 + columns) % columns;
                        b = (x0 + 1) % columns;
                    }
                    else
                    {
                        a = Math.Clamp(x0, 0, columns - 1);
                        b = Math.Clamp(x0 + 1, 0, columns - 1);
                    }
                    var value = float.Lerp(float.Lerp(grid[rowA + a], grid[rowA + b], fx), float.Lerp(grid[rowB + a], grid[rowB + b], fx), fy);
                    heights[y * width + x] = value;
                    sum += value;
                }
                var pole = Math.Clamp((MathF.Abs(latitude) - PoleFrom) / (PoleTo - PoleFrom), 0.0f, 1.0f);
                if (wraps && pole > 0.0f)
                {
                    for (var x = 0; x < width; x++)
                    {
                        heights[y * width + x] = float.Lerp(heights[y * width + x], sum / width, pole);
                    }
                }
            });
            return heights;
        }

        private static float[] Smooth(float[] source, int width, int height, float sigma)
        {
            var reach = (int)MathF.Ceiling(sigma * 3.0f);
            var weights = new float[reach * 2 + 1];
            for (var i = -reach; i <= reach; i++)
            {
                weights[i + reach] = MathF.Exp(-i * i / (2.0f * sigma * sigma));
            }
            var total = weights.Sum();
            var across = new float[source.Length];
            var result = new float[source.Length];
            Parallel.For(0, height, y =>
            {
                for (var x = 0; x < width; x++)
                {
                    var sum = 0.0f;
                    for (var i = -reach; i <= reach; i++)
                    {
                        sum += weights[i + reach] * source[y * width + Math.Clamp(x + i, 0, width - 1)];
                    }
                    across[y * width + x] = sum / total;
                }
            });
            Parallel.For(0, height, y =>
            {
                for (var x = 0; x < width; x++)
                {
                    var sum = 0.0f;
                    for (var i = -reach; i <= reach; i++)
                    {
                        sum += weights[i + reach] * across[Math.Clamp(y + i, 0, height - 1) * width + x];
                    }
                    result[y * width + x] = sum / total;
                }
            });
            return result;
        }

        /// <summary>The share of each pixel that is land, row 0 the north; null without the Natural Earth files, when the height decides.</summary>
        private static float[]? LandShare(GeoWaterMask? mask, float west, float east, float south, float north, int width, int height)
        {
            if (mask is not { HasAnyData: true })
            {
                return null;
            }
            var land = new float[width * height];
            // In bands, each rasterized on its own: the whole globe at once would be 300 MB of samples.
            const int band = 64;
            Parallel.For(0, (height + band - 1) / band, index =>
            {
                var top = index * band;
                var rows = Math.Min(band, height - top);
                var bandNorth = north - (float)top / height * (north - south);
                var bandSouth = north - (float)(top + rows) / height * (north - south);
                var columns = width * CoastSamples;
                var samples = rows * CoastSamples;
                var water = new bool[columns * samples];
                foreach (var set in mask.Sets)
                {
                    set.RasterizeInto(water, west, east, bandSouth, bandNorth, columns, samples);
                }
                for (var y = 0; y < rows; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var dry = 0;
                        for (var j = 0; j < CoastSamples; j++)
                        {
                            // The raster's rows run from the south.
                            var row = (samples - 1 - (y * CoastSamples + j)) * columns + x * CoastSamples;
                            for (var i = 0; i < CoastSamples; i++)
                            {
                                if (!water[row + i])
                                {
                                    dry++;
                                }
                            }
                        }
                        land[(top + y) * width + x] = dry / (float)(CoastSamples * CoastSamples);
                    }
                }
            });
            return land;
        }

        /// <summary>The picture of a grid of heights (row 0 the north) and how much of each pixel is land.</summary>
        public static ManaImage Pack(float[] heights, float[]? land, int width, int height, float south, float north, float degreesPerPixel, float relief)
        {
            var pixels = new byte[width * height * 4];
            var metresDown = (north - south) / height * EarthMetresPerDegree;
            Parallel.For(0, height, y =>
            {
                var latitude = north - (y + 0.5f) / height * (north - south);
                var metresAcross = degreesPerPixel * EarthMetresPerDegree * MathF.Max(0.15f, MathF.Cos(latitude * MathF.PI / 180.0f));
                var above = Math.Max(0, y - 1);
                var below = Math.Min(height - 1, y + 1);
                for (var x = 0; x < width; x++)
                {
                    var left = Math.Max(0, x - 1);
                    var right = Math.Min(width - 1, x + 1);
                    var acrossSlope = (heights[y * width + right] - heights[y * width + left]) / (Math.Max(1, right - left) * metresAcross) * relief;
                    var downSlope = (heights[below * width + x] - heights[above * width + x]) / (Math.Max(1, below - above) * metresDown) * relief;
                    var length = MathF.Sqrt(1.0f + acrossSlope * acrossSlope + downSlope * downSlope);
                    var metres = heights[y * width + x];
                    var dry = metres >= 0.0f ? 1.0f : 0.0f;
                    if (land != null)
                    {
                        dry = land[y * width + x];
                    }
                    var o = (y * width + x) * 4;
                    pixels[o] = Store(PackHeight(metres));
                    pixels[o + 1] = Store(0.5f + 0.5f * acrossSlope / length);
                    pixels[o + 2] = Store(0.5f + 0.5f * downSlope / length);
                    pixels[o + 3] = (byte)(dry * 255.0f + 0.5f);
                }
            });
            return new ManaImage(width, height, pixels);
        }

        private static byte Store(float value) => Stored[(int)(Math.Clamp(value, 0.0f, 1.0f) * (Stored.Length - 1) + 0.5f)];

        private static byte[] BuildStored()
        {
            var table = new byte[16384];
            for (var i = 0; i < table.Length; i++)
            {
                var linear = i / (float)(table.Length - 1);
                var stored = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1.0f / 2.4f) - 0.055f;
                table[i] = (byte)(stored * 255.0f + 0.5f);
            }
            return table;
        }
    }
}

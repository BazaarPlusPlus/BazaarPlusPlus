namespace BazaarPlusPlus.Game.Screenshots;

internal static class BicubicResize
{
    private readonly record struct Kernel(int Start, float[] Weights);

    public static RgbImage Fit(RgbImage source, int edge, CancellationToken token)
    {
        int longest = Math.Max(source.Width, source.Height);
        if (longest <= edge)
            return source;
        int Scale(int size) => Math.Max(1, (int)Math.Round((double)size * edge / longest));
        int width = Scale(source.Width),
            height = Scale(source.Height);
        var columns = Kernels(source.Width, width);
        var rows = Kernels(source.Height, height);
        var result = new byte[width * height * 3];

        // Reuse horizontally filtered rows while the vertical kernel overlaps them.
        var cache = new float[rows.Max(row => row.Weights.Length)][];
        int next = 0;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[y];
            for (; next < row.Start + row.Weights.Length; next++)
            {
                var line = cache[next % cache.Length] ??= new float[width * 3];
                for (int x = 0; x < width; x++)
                {
                    var col = columns[x];
                    int start = 3 * (next * source.Width + col.Start);
                    for (int c = 0; c < 3; c++)
                    {
                        float sum = 0;
                        for (int k = 0; k < col.Weights.Length; k++)
                            sum += source.Pixels[start + 3 * k + c] * col.Weights[k];
                        line[x * 3 + c] = sum;
                    }
                }
            }
            for (int i = 0; i < width * 3; i++)
            {
                float sum = 0;
                for (int k = 0; k < row.Weights.Length; k++)
                    sum += cache[(row.Start + k) % cache.Length][i] * row.Weights[k];
                result[y * width * 3 + i] = (byte)Math.Clamp((int)(sum + 0.5f), 0, 255);
            }
        }
        return new(width, height, result);
    }

    private static Kernel[] Kernels(int input, int output)
    {
        var kernels = new Kernel[output];
        double scale = (double)input / output;
        for (int i = 0; i < output; i++)
        {
            double center = (i + 0.5) * scale - 0.5;
            int start = Math.Max(0, (int)Math.Ceiling(center - 2 * scale));
            int end = Math.Min(input - 1, (int)Math.Floor(center + 2 * scale));
            var weights = new float[end - start + 1];
            // Scale the Catmull-Rom support with the reduction ratio to avoid aliasing.
            float total = 0;
            for (int k = 0; k < weights.Length; k++)
            {
                double x = Math.Abs((start + k - center) / scale);
                weights[k] = (float)(
                    x < 1 ? 1 + x * x * (1.5 * x - 2.5) : 0.5 * (2 - x) * (2 - x) * (1 - x)
                );
                total += weights[k];
            }
            for (int k = 0; k < weights.Length; k++)
                weights[k] /= total;
            kernels[i] = new(start, weights);
        }
        return kernels;
    }
}

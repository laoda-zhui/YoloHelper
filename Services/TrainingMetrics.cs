using System.Globalization;

namespace YoloStudio.Services;

internal readonly record struct TrainingMetricPoint(int Epoch, double Value);
internal sealed record TrainingMetricSeries(string Name, IReadOnlyList<TrainingMetricPoint> Points);
internal sealed record TrainingParameters(int? Epochs, int? ImageSize, int? Batch);

internal sealed record TrainingMetrics(string CsvPath, int LastEpoch, IReadOnlyList<TrainingMetricSeries> Series,
    TrainingParameters Parameters)
{
    public static TrainingMetrics? Load(TrainingRun run)
    {
        var weights = Path.GetDirectoryName(run.WeightPath);
        var trained = string.Equals(Path.GetFileName(weights), "weights", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(weights) : null;
        var output = run.OutputDirectory;
        string?[] directories = [string.IsNullOrWhiteSpace(output) ? null : Path.Combine(output, "trained"), trained, output];
        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                var csv = Path.Combine(directory, "results.csv");
                if (File.Exists(csv) && ReadCsv(csv, directory) is { } metrics) return metrics;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    internal static TrainingMetrics? ReadLive(string directory)
    {
        try { return ReadCsv(Path.Combine(directory, "results.csv"), directory); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static TrainingMetrics? ReadCsv(string csv, string directory)
    {
        using var reader = File.ReadLines(csv).GetEnumerator();
        if (!reader.MoveNext()) return null;
        var headers = reader.Current.Split(',', StringSplitOptions.TrimEntries);
        int epochColumn = Array.FindIndex(headers, header => header.Equals("epoch", StringComparison.OrdinalIgnoreCase));
        if (epochColumn < 0) return null;

        var columns = headers.Select((name, index) => (Name: name, Index: index))
            .Where(column => IsMetric(column.Name)).DistinctBy(column => column.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (columns.Length == 0) return null;

        var rows = new SortedDictionary<int, double?[]>();
        while (reader.MoveNext())
        {
            var fields = reader.Current.Split(',');
            if (fields.Length != headers.Length ||
                !int.TryParse(fields[epochColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out var epoch) || epoch < 0)
                continue;

            var values = new double?[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                if (double.TryParse(fields[columns[i].Index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    double.IsFinite(value)) values[i] = value;
            }
            rows[epoch] = values;
        }

        if (rows.Count == 0) return null;
        var series = columns.Select((column, index) => new TrainingMetricSeries(column.Name, rows
                .Where(row => row.Value[index].HasValue)
                .Select(row => new TrainingMetricPoint(row.Key, row.Value[index]!.Value)).ToArray()))
            .Where(series => series.Points.Count > 0).ToArray();
        return series.Length == 0 ? null : new TrainingMetrics(csv, rows.Last().Key, series, ReadParameters(directory));
    }

    private static bool IsMetric(string header) =>
        header.StartsWith("metrics/", StringComparison.OrdinalIgnoreCase) && header.Length > "metrics/".Length ||
        (header.StartsWith("train/", StringComparison.OrdinalIgnoreCase) ||
         header.StartsWith("val/", StringComparison.OrdinalIgnoreCase)) &&
        (header.EndsWith("_loss", StringComparison.OrdinalIgnoreCase) || header.EndsWith("/loss", StringComparison.OrdinalIgnoreCase));

    private static TrainingParameters ReadParameters(string directory)
    {
        int? epochs = null, imageSize = null, batch = null;
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(directory, "args.yaml")))
            {
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                var field = line.Split(':', 2, StringSplitOptions.TrimEntries);
                if (field.Length != 2 || !int.TryParse(field[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                    continue;

                switch (field[0])
                {
                    case "epochs" when value > 0: epochs = value; break;
                    case "imgsz" when value > 0: imageSize = value; break;
                    case "batch" when value > 0 || value == -1: batch = value; break;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new TrainingParameters(epochs, imageSize, batch);
    }
}

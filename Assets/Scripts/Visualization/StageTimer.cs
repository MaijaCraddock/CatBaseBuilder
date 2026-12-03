using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

// Times the stages of a piece of work: Lap("name") records the time since the previous lap. Used to see where world generation spends its time
// (VoronoiCellObjects.Timings, TileMap.Timings).
public class StageTimer
{
    readonly Stopwatch watch = Stopwatch.StartNew();
    readonly List<KeyValuePair<string, double>> laps = new List<KeyValuePair<string, double>>();
    double last;

    public void Lap(string name)
    {
        double now = watch.Elapsed.TotalMilliseconds;
        laps.Add(new KeyValuePair<string, double>(name, now - last));
        last = now;
    }

    public double TotalMilliseconds { get { return last; } }
    public IReadOnlyList<KeyValuePair<string, double>> Laps { get { return laps; } }

    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var lap in laps) sb.Append(lap.Key).Append(' ').Append(lap.Value.ToString("F0")).Append(" ms, ");
        sb.Append("total ").Append(last.ToString("F0")).Append(" ms");
        return sb.ToString();
    }
}

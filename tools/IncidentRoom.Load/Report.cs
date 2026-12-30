using System.Globalization;
using System.Text;

namespace IncidentRoom.Load;

/// <summary>Collects the numbers as Markdown, and what makes the run a failure.</summary>
internal sealed class Report
{
    private readonly StringBuilder _text = new();
    private readonly List<string> _failures = [];

    public IReadOnlyList<string> Failures => _failures;

    public void Line(string line = "")
    {
        _text.Append(line).Append('\n');
        Console.WriteLine(line);
    }

    public void Expect(bool holds, string otherwise)
    {
        if (!holds)
        {
            _failures.Add(otherwise);
        }
    }

    public override string ToString() => _text.ToString();

    public static string Ms(double value) => value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";

    /// <param name="sorted">Smallest first.</param>
    public static double At(IReadOnlyList<double> sorted, double share) =>
        sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))];
}

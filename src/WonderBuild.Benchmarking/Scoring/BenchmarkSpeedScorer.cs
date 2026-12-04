using System;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>
/// Piecewise-linear speed score (0-10) anchored on &lt;= 7s = 10.0.
/// Failed or unparseable calls always receive 0 so fast error responses cannot inflate speed ratings.
/// </summary>
public static class BenchmarkSpeedScorer
{
    private static readonly (double Seconds, double Score)[] Curve =
    {
        (7.0, 10.0),
        (12.0, 8.0),
        (20.0, 6.0),
        (35.0, 3.5),
        (60.0, 1.0),
        (75.0, 0.0)
    };

    public static double Score(double elapsedSeconds, bool callValid)
    {
        if (!callValid || double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds) || elapsedSeconds < 0)
        {
            return 0.0;
        }

        if (elapsedSeconds <= Curve[0].Seconds)
        {
            return 10.0;
        }

        for (int i = 1; i < Curve.Length; i++)
        {
            var (prevSec, prevScore) = Curve[i - 1];
            var (nextSec, nextScore) = Curve[i];
            if (elapsedSeconds <= nextSec)
            {
                double t = (elapsedSeconds - prevSec) / (nextSec - prevSec);
                return Math.Round(prevScore + t * (nextScore - prevScore), 1, MidpointRounding.AwayFromZero);
            }
        }

        return 0.0;
    }
}

namespace Wx.Core;

/// <summary>Horizontal wind. U blows toward the east and V toward the north.</summary>
public readonly record struct WindVector(double UMps, double VMps)
{
    public double SpeedMps => Math.Sqrt((UMps * UMps) + (VMps * VMps));

    /// <summary>True direction the wind blows from, in [0, 2π). Zero when calm.</summary>
    public double FromRad
    {
        get
        {
            if (UMps == 0 && VMps == 0)
            {
                return 0;
            }

            var angle = Math.Atan2(-UMps, -VMps);
            return angle < 0 ? angle + (2 * Math.PI) : angle;
        }
    }

    public static WindVector FromDirection(double fromRad, double speedMps) =>
        new(-speedMps * Math.Sin(fromRad), -speedMps * Math.Cos(fromRad));

    public static WindVector Lerp(WindVector a, WindVector b, double weight) =>
        new(double.Lerp(a.UMps, b.UMps, weight), double.Lerp(a.VMps, b.VMps, weight));
}

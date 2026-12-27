using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Wx.Core;

namespace Wx.Sim;

/// <summary>Talks to WxClouds.dll inside P3D through shared memory. native/WxClouds/CloudLink.h describes the layout.</summary>
public sealed class SharedMemoryAddOn : ICloudAddOn
{
    internal const string DefaultName = @"Local\P3DLiveWeather.Clouds.2";
    internal const int Size = ReplyAt + 16 + (MaxLayers * LayerSize);
    internal const int StateAt = 4;
    internal const int CommandAt = 8;
    internal const int StationAt = 12;
    internal const int CountAt = 20;
    internal const int LayersAt = 24;
    internal const int LayerSize = 44;
    internal const int MaxLayers = 8;
    internal const int TextAt = LayersAt + (MaxLayers * LayerSize);
    internal const int ReplyAt = TextAt + MaxText;
    private const int MaxText = 2048;
    private const int Magic = 0x43585750;
    private const int SetCommand = 1;

    // The add-on works between two frames, so this is long unless the sim is busy loading.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly unsafe byte* memory;

    public unsafe SharedMemoryAddOn(string name = DefaultName)
    {
        file = MemoryMappedFile.CreateOrOpen(name, Size);
        view = file.CreateViewAccessor(0, Size);
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref memory);

        // Something may be left of an earlier run of ours. Only the sim ends what it has begun.
        Change(from: State.Asked, to: State.Idle);
        Change(from: State.Done, to: State.Idle);
        Volatile.Write(ref *(int*)memory, Magic);
    }

    private enum State { Idle, Asked, Serving, Done }

    public bool HasAnswered => Now == State.Done;

    private State Now => (State)Volatile.Read(ref StateValue);

    /// <summary>The layers P3D had after the last request it answered, in metres. For probes only.</summary>
    public unsafe IReadOnlyList<(int Oktas, double BaseM, double TopM)> Layers
    {
        get
        {
            var layers = new (int, double, double)[Math.Clamp(*(int*)(memory + ReplyAt + 12), 0, MaxLayers)];
            for (var i = 0; i < layers.Length; i++)
            {
                var layer = (int*)(memory + ReplyAt + 16 + (i * LayerSize));
                layers[i] = (layer[1], ((float*)layer)[7], ((float*)layer)[8]);
            }

            return layers;
        }
    }

    public void Ask()
    {
        if (Now is State.Idle or State.Done)
        {
            Write(command: 0, "", []);
            Volatile.Write(ref StateValue, (int)State.Asked);
        }
    }

    public async Task<bool> SetAsync(string text, IReadOnlyList<CloudLayer> clouds)
    {
        if (Now is State.Asked or State.Serving || text.Length >= MaxText || clouds.Count > MaxLayers)
        {
            return false;
        }

        Write(SetCommand, text, clouds);
        Volatile.Write(ref StateValue, (int)State.Asked);
        var askedAt = Stopwatch.GetTimestamp();
        while (Now != State.Done)
        {
            if (Stopwatch.GetElapsedTime(askedAt) > Patience && Change(from: State.Asked, to: State.Idle))
            {
                return false;
            }

            // It is doing it. If it never ends, the sim has crashed or the add-on gave up.
            if (Stopwatch.GetElapsedTime(askedAt) > Patience * 2)
            {
                return false;
            }

            await Task.Delay(5).ConfigureAwait(false);
        }

        return Result == 0;
    }

    public void Dispose()
    {
        // Nobody will read the answer, and the weather may be old by then.
        Change(from: State.Asked, to: State.Idle);
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
    }

    private unsafe ref int StateValue => ref *(int*)(memory + StateAt);

    private unsafe int Result => *(int*)(memory + ReplyAt);

    private bool Change(State from, State to) => Interlocked.CompareExchange(ref StateValue, (int)to, (int)from) == (int)from;

    private unsafe void Write(int command, string text, IReadOnlyList<CloudLayer> clouds)
    {
        var request = new Span<byte>(memory + CommandAt, ReplyAt - CommandAt);
        request.Clear();
        MemoryMarshal.Write(request, command);
        Encoding.ASCII.GetBytes(SingleField.StationId, new Span<byte>(memory + StationAt, 8));
        *(int*)(memory + CountAt) = clouds.Count;
        for (var i = 0; i < clouds.Count; i++)
        {
            Write(clouds[i], (int*)(memory + LayersAt + (i * LayerSize)));
        }

        Encoding.ASCII.GetBytes(text, new Span<byte>(memory + TextAt, MaxText));
    }

    /// <summary>
    /// The numbers are those of the SDK's WeatherSystemTypes.h. P3D 5.4.9 drops the top's shape, the turbulence and the
    /// icing without a word, so nothing may depend on them.
    /// </summary>
    private static unsafe void Write(CloudLayer cloud, int* to)
    {
        to[0] = cloud.Type switch { CloudType.CI => 1, CloudType.ST => 2, CloudType.CU => 3, _ => 4 };
        to[1] = cloud.Oktas;
        to[2] = cloud.Top switch { CloudTop.Flat => 0, CloudTop.Round => 1, _ => 2 };
        to[3] = cloud.Turbulence switch { Turbulence.None => 0, Turbulence.Light => 1, Turbulence.Moderate => 2, Turbulence.Heavy => 3, _ => 4 };
        to[4] = cloud.PrecipitationType switch { PrecipitationType.None => 0, PrecipitationType.Snow => 2, _ => 1 };
        to[5] = cloud.PrecipitationRate switch { PrecipitationRate.VeryLight => 0, PrecipitationRate.Light => 1, PrecipitationRate.Moderate => 2, PrecipitationRate.Heavy => 3, _ => 4 };
        to[6] = cloud.Icing switch { Icing.None => 0, Icing.Trace => 1, Icing.Light => 2, Icing.Moderate => 3, _ => 4 };
        var heights = (float*)(to + 7);
        heights[0] = (float)cloud.BaseM;
        heights[1] = (float)cloud.TopM!.Value;
        heights[2] = 0;
        heights[3] = (float)cloud.PrecipitationBaseM;
    }
}

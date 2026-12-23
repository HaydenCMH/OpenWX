using System.Diagnostics;
using System.Threading.Channels;
using Wx.Core;

namespace Wx.Sim;

/// <summary>
/// An in-memory stand-in for tests and replay. It stores strings and hands them back, and
/// raises the documented exceptions. It says nothing about how P3D really behaves.
/// </summary>
/// <param name="ambient">Fills in the weather wherever the aircraft is moved to.</param>
/// <param name="keepSent">False for long runs, so that <see cref="Sent"/> does not grow without end.</param>
/// <param name="airspace">Gives it built-in stations, and weather at the aircraft that follows from what is sent.</param>
public sealed class FakeSimLink(AircraftState aircraft, Func<AircraftState, AircraftState>? ambient = null, SimAirspace? airspace = null, bool keepSent = true) : ISimLink
{
    private readonly Channel<SimMessage> messages = Channel.CreateUnbounded<SimMessage>();
    private readonly Dictionary<string, (double AltitudeM, string? Observation)> stations = [];
    private readonly List<SimCommand> sent = [];
    private readonly Lock gate = new();
    private AircraftState current = aircraft;
    private uint packets;
    private bool gone;
    private SimAirspace? airspace = airspace;

    public ChannelReader<SimMessage> Messages => messages.Reader;

    public IReadOnlyList<SimCommand> Sent
    {
        get
        {
            lock (gate)
            {
                return [.. sent];
            }
        }
    }

    public Task<uint> SendAsync(SimCommand command)
    {
        lock (gate)
        {
            if (gone)
            {
                return Task.FromException<uint>(new SimDisconnectedException("The sim connection has ended."));
            }

            if (packets++ == 0)
            {
                Post(new SimOpened("FakeSim", new Version(0, 0, 0, 0)));
                Post(current);
            }

            if (keepSent)
            {
                sent.Add(command);
            }

            Handle(command, packets);
            return Task.FromResult(packets);
        }
    }

    /// <summary>Flies the aircraft here and returns its state, with the weather it meets.</summary>
    public AircraftState Fly(AircraftState state)
    {
        lock (gate)
        {
            current = airspace?.Fill(state) ?? state;
            return current;
        }
    }

    /// <summary>Reports this, as if it happened in the sim.</summary>
    public void Say(SimMessage message) => Post(message);

    /// <summary>Starts over with this airspace, as if every station and string were forgotten.</summary>
    public void LoadFlight(SimAirspace fresh)
    {
        lock (gate)
        {
            stations.Clear();
            airspace = fresh;
        }
    }

    /// <summary>Ends the sim. If it crashed, the next command is the first to notice.</summary>
    public void Quit(bool crashed)
    {
        lock (gate)
        {
            gone = true;
            if (!crashed)
            {
                messages.Writer.TryComplete();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        messages.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private void Handle(SimCommand command, uint packetId)
    {
        switch (command)
        {
            case SimCommand.SetModeCustom:
                airspace?.SetMode(isGlobal: false);
                Post(new WeatherModeChanged(WeatherMode.Custom));
                break;
            case SimCommand.SetModeGlobal:
                airspace?.SetMode(isGlobal: true);
                Post(new WeatherModeChanged(WeatherMode.Global));
                break;
            case SimCommand.CreateStation c:
                if (airspace?.Create(c.Id, GeoPoint.FromDegrees(c.LatitudeDeg, c.LongitudeDeg), c.AltitudeM) == false || !stations.TryAdd(c.Id, (c.AltitudeM, null)))
                {
                    Reject(16);
                }

                break;
            case SimCommand.RemoveStation c when !stations.Remove(c.Id):
                Reject(17);
                break;
            case SimCommand.SetObservation c:
                var decoded = ObservationDecoder.Decode(c.Text);
                var id = decoded.Observation.StationId;
                if (decoded.Unrecognised.Count > 0 || c.Text.Length > ObservationEncoder.MaxLength || (id != "GLOB" && !stations.ContainsKey(id) && airspace?.Has(id) != true))
                {
                    Reject(14);
                }
                else
                {
                    stations[id] = (stations.GetValueOrDefault(id).AltitudeM, c.Text);
                    airspace?.Set(decoded.Observation);
                }

                break;
            case SimCommand.RequestStation c:
                Reply(c.RequestId, c.Id);
                break;
            case SimCommand.RequestNearestStation c:
                Reply(c.RequestId, stations.Keys.FirstOrDefault(""));
                break;
            case SimCommand.RequestInterpolated c:
                Reply(c.RequestId, stations.Keys.FirstOrDefault(""));
                break;
            case SimCommand.MoveAircraft c:
                current = current with { LatitudeDeg = c.LatitudeDeg, LongitudeDeg = c.LongitudeDeg, AltitudeM = c.AltitudeM, OnGround = c.OnGround, ParkingBrakeSet = false };
                Post(ambient is null ? current : ambient(current));
                break;
            case SimCommand.ToggleParkingBrake:
                current = current with { ParkingBrakeSet = !current.ParkingBrakeSet };
                Post(current);
                break;
            case SimCommand.SubscribeFrames:
                Post(new FrameRendered(Stopwatch.GetTimestamp()));
                break;
        }

        void Reject(uint code) => Post(new SimException(code, packetId, 0, command));

        void Reply(uint requestId, string id)
        {
            if (stations.TryGetValue(id, out var station) && station.Observation is { } text)
            {
                Post(new ObservationReceived(requestId, $"{id}&A{station.AltitudeM:F0}{text[id.Length..]}"));
            }
            else
            {
                Reject(15);
            }
        }
    }

    private void Post(SimMessage message) => messages.Writer.TryWrite(message);
}

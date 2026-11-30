using System.IO.Pipes;
using ThinkFan.Ipc;
using Xunit;

namespace ThinkFan.Ipc.Tests;

public sealed class MessageCodecTests
{
    [Fact]
    public void Every_message_type_round_trips()
    {
        IpcMessage[] messages =
        [
            new HelloMessage("ThinkFan.UI", 1),
            new StatusMessage("smart", 2, 2100, [54, 52], "bios", "balanced", true, true, true, null, 54, 54,
                new Dictionary<string, int> { ["silent"] = 64, ["balanced"] = 56, ["performance"] = 48 }, 56,
                FanCurvePolicy.Defaults, FanCurvePolicy.Defaults["balanced"]),
            new SetModeMessage(FanMode.Manual),
            new SetLevelMessage(64),
            new SetProfileMessage("balanced"),
            new SetThresholdMessage("balanced", 62),
            new SetCurveMessage("balanced", new FanCurveDto([new(35, 15), new(60, 55), new(80, 100)], 2)),
            new HeartbeatMessage(123456),
            new AckMessage("req-1"),
            new ErrorMessage("denied", "not allowed", "req-2")
        ];

        foreach (var message in messages)
        {
            var line = MessageCodec.SerializeLine(message);
            Assert.EndsWith("\n", line);
            Assert.Equal(line, MessageCodec.SerializeLine(MessageCodec.ParseLine(line)));
        }
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        var parsed = MessageCodec.ParseLine("{\"type\":\"hello\",\"client\":\"ui\",\"protocolVersion\":1,\"futureField\":true}");
        Assert.Equal(new HelloMessage("ui", 1), parsed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"type\":\"unknown\"}")]
    [InlineData(" ")]
    public void Malformed_lines_are_rejected(string line) =>
        Assert.Throws<IpcProtocolException>(() => MessageCodec.ParseLine(line));

    [Fact]
    public void Oversized_line_is_rejected()
    {
        Assert.Throws<IpcProtocolException>(() => MessageCodec.ParseLine(new string('x', 33), maxLineBytes: 32));
    }

    [Fact]
    public async Task Named_pipe_client_and_server_exchange_a_message()
    {
        await using var server = IpcPipe.CreateServer();
        await using var client = IpcPipe.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var waitForClient = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await waitForClient;

        var expected = new StatusMessage("Smart", 3, 2800, [45.0, 51.25], "service");
        var readMessage = IpcPipe.ReadMessageAsync(server, cancellationToken: timeout.Token).AsTask();
        await IpcPipe.WriteMessageAsync(client, expected, timeout.Token);
        var actual = await readMessage;

        Assert.Equal(expected.Mode, Assert.IsType<StatusMessage>(actual).Mode);
        var status = Assert.IsType<StatusMessage>(actual);
        Assert.Equal(expected.FanLevel, status.FanLevel);
        Assert.Equal(expected.Rpm, status.Rpm);
        Assert.Equal(expected.Temps, status.Temps);
        Assert.Equal(expected.FanController, status.FanController);
    }

    [Fact]
    public async Task Stream_reader_rejects_oversized_line()
    {
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"client\":\"long\"}\n"));
        await Assert.ThrowsAsync<IpcProtocolException>(async () => await MessageCodec.ReadAsync(stream, maxLineBytes: 8));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(12.5, 1)]
    [InlineData(25, 2)]
    [InlineData(37.5, 3)]
    [InlineData(50, 4)]
    [InlineData(62.5, 5)]
    [InlineData(75, 6)]
    [InlineData(87.5, 7)]
    [InlineData(94, 0x40)]
    [InlineData(100, 0x40)]
    public void Percent_to_ec_level_maps_cleanly_across_all_nine_states(double percent, int expectedRaw) =>
        Assert.Equal(expectedRaw, FanCurvePolicy.PercentToEcLevel(percent));

    [Fact]
    public void Curve_translation_applies_linear_interpolation_and_downward_hysteresis()
    {
        var curve = new FanCurveDto([new(40, 25), new(60, 50), new(80, 100)], HysteresisC: 3);

        // Initial evaluation at 60 C -> 50% -> L4
        Assert.Equal(4, FanCurvePolicy.EvaluateEcLevel(curve, 60, null));
        // Heating to 80 C -> 100% -> Disengaged (0x40) immediately
        Assert.Equal(FanCurvePolicy.DisengagedRaw, FanCurvePolicy.EvaluateEcLevel(curve, 80, 4));
        // Cooling slightly within hysteresis -> held at 0x40; cooling past hysteresis drops cleanly
        Assert.Equal(FanCurvePolicy.DisengagedRaw, FanCurvePolicy.EvaluateEcLevel(curve, 76, FanCurvePolicy.DisengagedRaw));
        Assert.Equal(2, FanCurvePolicy.EvaluateEcLevel(curve, 35, 4));
    }

    [Fact]
    public void Curve_validation_rejects_invalid_shapes_and_bounds()
    {
        Assert.False(FanCurvePolicy.Validate("unknown", FanCurvePolicy.Defaults["balanced"], out _));
        Assert.False(FanCurvePolicy.Validate("balanced", new([new(40, 25)], 2), out _));
        Assert.False(FanCurvePolicy.Validate("balanced", new([new(50, 25), new(50, 60)], 2), out _));
        Assert.False(FanCurvePolicy.Validate("balanced", new([new(15, 25), new(60, 60)], 2), out _));
        Assert.False(FanCurvePolicy.Validate("balanced", new([new(40, 25), new(60, 110)], 2), out _));
        Assert.False(FanCurvePolicy.Validate("balanced", new([new(40, 25), new(60, 60)], 11), out _));
        Assert.True(FanCurvePolicy.Validate("balanced", new([new(40, 25), new(60, 60), new(80, 100)], 2), out _));
    }
}

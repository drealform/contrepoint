using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>A pinned room is one pin that reads as the room's steps when it is read, and goes when the room does.</summary>
public sealed class ArchRoomPinsTests
{
    private static ArchLevel1Graph TwoRooms(params ArchStepNode[] extra) => new("sub:core",
        new[]
        {
            new ArchStepNode("step:m1", "sub:core", "M1", "m", FlowId: "f:main"),
            new ArchStepNode("step:r1", "sub:core", "R1", "r", FlowId: "f:room"),
            new ArchStepNode("step:r2", "sub:core", "R2", "r", FlowId: "f:room")
        }.Concat(extra).ToList(),
        new[] { new ArchStepEdge("e1", "step:m1", "step:r1") },
        Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:room", "Retry") });

    private static WorkspaceArchitectureRecord Record(ArchLevel1Graph graph, params string[] pins) =>
        new("ws", null, new[] { new ArchSubsystemNode("sub:core", "Core", "", Array.Empty<string>(), "src/Core", Level1Graph: graph) },
            Array.Empty<ArchSubsystemEdge>(), SelectedNodeIds: pins);

    [Fact]
    public void A_room_pin_reads_as_the_rooms_steps_as_they_are_now()
    {
        string pin = ArchRoomPins.IdFor("sub:core", "f:room");
        var record = Record(TwoRooms(), pin, "step:m1");

        Assert.Equal(new[] { "step:r1", "step:r2", "step:m1" }, ArchRoomPins.Expand(record, record.SelectedNodeIds));

        // A step the room gains later (Remap this room, Map the rest) is pinned with it, with no new pin.
        var grown = Record(TwoRooms(new ArchStepNode("step:r3", "sub:core", "R3", "r", FlowId: "f:room")), pin);
        Assert.Equal(new[] { "step:r1", "step:r2", "step:r3" }, ArchRoomPins.Expand(grown, grown.SelectedNodeIds));
        Assert.Equal("Core ▸ Retry (room)", ArchRoomPins.Label(grown, pin));
    }

    [Fact]
    public void A_room_pin_stays_while_the_room_exists_and_goes_with_it()
    {
        string pin = ArchRoomPins.IdFor("sub:core", "f:room");
        var record = Record(TwoRooms(), pin);

        // An Update that keeps the room keeps the pin.
        var kept = ArchPatchReconciler.ApplyToRecord(record, TwoRooms());
        Assert.Equal(new[] { pin }, kept.SelectedNodeIds);

        // A map of one flow has no rooms: the pin goes, and a gone room expands to nothing.
        var oneFlow = new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:m1", "sub:core", "M1", "m") }, Array.Empty<ArchStepEdge>());
        var gone = ArchPatchReconciler.ApplyToRecord(record, oneFlow);
        Assert.Empty(gone.SelectedNodeIds!);
        Assert.Empty(ArchRoomPins.Expand(Record(oneFlow), new[] { pin }));
    }
}

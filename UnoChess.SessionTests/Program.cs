using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using UnoChess.Core;
using UnoChess.Web.Services;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
int passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine($"PASS {name}"); passed++; }
var hostRuntime = new FakeRuntime();
var guestRuntime = new FakeRuntime();
await using var host = new GameSession(hostRuntime, new FakeNavigation());
await using var guest = new GameSession(guestRuntime, new FakeNavigation());
await host.CreateRoom();
SetSessionGame(host, FindGame((hostView, _) => hostView.CurrentPlayer == 0));
Check(host.IsHost && host.RoomCode == "ABCDEFGH" && host.View is null, "Host waits for guest before exposing playable match");
await guest.JoinRoom("abcd-efgh");
Check(!guest.IsHost && guest.Seat == 1 && guest.RoomCode == "ABCDEFGH", "Guest normalizes code and receives fixed seat");
await guest.OnConnected();
await host.OnConnected();
var firstSnapshot = hostRuntime.Module.Sent.Last();
await guest.OnMessage(firstSnapshot);
Check(host.View!.Hand.Count == 5 && guest.View!.Hand.Count == 5, "JSON state roundtrip deals five cards to each browser");
Check(host.Seat == 0 && guest.Seat == 1 && host.View.PlayerColors.SequenceEqual(guest.View!.PlayerColors) &&
    host.View.PlayerColors[host.View.CurrentPlayer] == PieceColor.White && guest.View.CurrentPlayer == host.View.CurrentPlayer,
    "Both browsers receive the same initial army assignment and White moves first without changing network seats");
Check(!host.View.Hand.Select(c => c.Id).Intersect(guest.View!.Hand.Select(c => c.Id)).Any(), "Guest receives its own hand, with no host cards");
Check(!firstSnapshot.Contains("drawPile", StringComparison.OrdinalIgnoreCase), "Snapshot does not contain draw pile");
var legacySnapshot = JsonNode.Parse(firstSnapshot)!;
legacySnapshot["view"]!.AsObject().Remove("pendingDrawCount");
await guest.OnMessage(legacySnapshot.ToJsonString());
Check(guest.View!.PendingDrawCount == 0, "Snapshots without a draw penalty field default to no pending penalty");
var gameId = JsonDocument.Parse(firstSnapshot).RootElement.GetProperty("gameId").GetString();
var revision = host.View.Revision;
await host.OnMessage(JsonSerializer.Serialize(new { type = "action", version = 1, gameId, revision, action = new GameAction { Kind = "draw" } }, options));
Check(host.View.Revision == revision, "Guest cannot act during host turn");
Check(JsonDocument.Parse(hostRuntime.Module.Sent.Last()).RootElement.GetProperty("error").GetString() == "Wait for your turn.", "Rejected guest action returns a clear error");
var messageCount = hostRuntime.Module.Sent.Count;
await host.OnMessage(JsonSerializer.Serialize(new { type = "action", version = 1, gameId = "wrong", revision, action = new GameAction { Kind = "draw" } }, options));
Check(messageCount == hostRuntime.Module.Sent.Count, "Actions for another game are ignored");
await host.OnMessage("not-json");
Check(host.View.Revision == revision, "Malformed JSON cannot alter game");
var playable = host.View.Hand.FirstOrDefault(c => Match(c, host.View));
await host.Submit(playable is null ? new GameAction { Kind = "draw" } : new GameAction { Kind = "play", CardId = playable.Id });
Check(host.View.Revision == revision + 1, "Host validates and applies one action");
await guest.OnMessage(hostRuntime.Module.Sent.Last());
Check(guest.View!.Revision == host.View.Revision && guest.View.HandCounts.SequenceEqual(host.View.HandCounts), "Guest synchronizes after host action");
await guest.OnMessage(firstSnapshot);
Check(guest.View.Revision == host.View.Revision, "Old snapshots do not rewind guest state");
await host.OnMessage(JsonSerializer.Serialize(new { type = "action", version = 1, gameId, revision, action = new GameAction { Kind = "draw" } }, options));
Check(JsonDocument.Parse(hostRuntime.Module.Sent.Last()).RootElement.GetProperty("error").GetString()!.Contains("position changed"), "Stale action revisions are rejected");
await guest.OnNetworkError("This room already has two players.");
await guest.OnDisconnected();
Check(guest.Error == "This room already has two players." && !guest.Connected, "Disconnect preserves room-full explanation");
var before = host.View.Revision;
await host.OnDisconnected();
await host.Submit(new GameAction { Kind = "draw" });
Check(host.View.Revision == before, "Disconnected matches cannot advance");
await host.StartLocal();
Check(host.IsLocal && host.Connected && host.View!.Hand.Count == 5 &&
    host.View.CurrentPlayer == host.Seat && host.View.PlayerColors[host.Seat] == PieceColor.White,
    "Pass-and-play starts without signaling and reveals the player assigned White");
await host.Leave();
Check(host.View is null && !host.HasRoom && !host.Connected, "Leaving clears room and private game state");
var delayedRuntime = new FakeRuntime();
delayedRuntime.Module.DelayCreate = true;
await using var delayed = new GameSession(delayedRuntime, new FakeNavigation());
var creating = delayed.CreateRoom();
Check(!creating.IsCompleted && delayed.Busy, "Creation remains busy while signaling is pending");
await delayed.Leave();
await creating;
Check(!delayed.Busy && !delayed.HasRoom && delayed.Error is null, "Cancelled creation cannot resurrect a left room");

var retryRuntime = new FakeRuntime();
retryRuntime.Module.JoinFailure = "The room connection could not start.\nInternal JavaScript details";
await using var retryGuest = new GameSession(retryRuntime, new FakeNavigation());
await retryGuest.JoinRoom("ABCDEFGH");
Check(!retryGuest.Busy && !retryGuest.Connected && !retryGuest.HasRoom && retryGuest.View is null &&
    retryGuest.Error == "The room connection could not start." && retryGuest.Status == "Could not join this room.",
    "A failed join clears Connecting busy state and exposes a concise error");
retryRuntime.Module.JoinFailure = null;
await retryGuest.JoinRoom("abcd-efgh");
Check(retryRuntime.Module.JoinCalls == 2 && retryGuest.RoomCode == "ABCDEFGH" && retryGuest.Seat == 1 &&
    !retryGuest.Busy && retryGuest.Error is null,
    "Retrying a failed join starts a fresh attempt and clears the old error");
await retryGuest.OnConnected();
await retryGuest.OnMessage(firstSnapshot);
Check(retryGuest.Connected && retryGuest.View?.Hand.Count == 5 && retryGuest.Status == "Connected." && retryGuest.Error is null,
    "A retried join receives the host snapshot and reaches a playable session");
await retryGuest.OnNetworkError("Room not found. Check the room code.");
Check(!retryGuest.Busy && !retryGuest.Connected && retryGuest.Error?.Contains("Room not found") == true,
    "A later connection failure also clears busy state for retry");
await retryGuest.JoinRoom("JKLMNPQR");
await retryGuest.OnConnected();
Check(retryRuntime.Module.JoinCalls == 3 && retryGuest.RoomCode == "JKLMNPQR" && retryGuest.Connected &&
    retryGuest.Error is null && retryGuest.View is null,
    "Retrying a network error clears the previous room's private snapshot");

var joinRuntime = new FakeRuntime();
joinRuntime.Module.DelayJoin = true;
await using var joiningGuest = new GameSession(joinRuntime, new FakeNavigation());
var failingJoin = joiningGuest.JoinRoom("ABCDEFGH");
Check(!failingJoin.IsCompleted && joiningGuest.Busy && !joiningGuest.Connected,
    "Join remains busy while its transport promise is pending");
joinRuntime.Module.PendingJoin!.SetException(new JSException("The signaling request failed."));
await failingJoin;
Check(!joiningGuest.Busy && !joiningGuest.HasRoom && joiningGuest.Error == "The signaling request failed.",
    "An asynchronously rejected join exits Connecting and permits another attempt");
var cancelledJoin = joiningGuest.JoinRoom("ABCDEFGH");
await joiningGuest.Leave();
await cancelledJoin;
Check(!joiningGuest.Busy && !joiningGuest.Connected && !joiningGuest.HasRoom && joiningGuest.View is null &&
    joiningGuest.Error is null && joiningGuest.Status == "Create or join a game.",
    "Cancelling a pending join cannot restore its room or display a stale cancellation error");
joinRuntime.Module.DelayJoin = false;
await joiningGuest.JoinRoom("JKLMNPQR");
await joiningGuest.OnConnected();
Check(joiningGuest.Connected && joiningGuest.RoomCode == "JKLMNPQR" && !joiningGuest.Busy && joiningGuest.Error is null,
    "Joining succeeds again after cancelling an earlier attempt");

// A transport may settle an old promise after cancellation. Keep that promise
// alive deliberately to verify the service's generation guard independently.
var lateJoinRuntime = new FakeRuntime();
lateJoinRuntime.Module.DelayJoin = true;
lateJoinRuntime.Module.CancelPendingOnClose = false;
await using var lateJoinGuest = new GameSession(lateJoinRuntime, new FakeNavigation());
var oldJoin = lateJoinGuest.JoinRoom("ABCDEFGH");
var oldJoinCompletion = lateJoinRuntime.Module.PendingJoin!;
await lateJoinGuest.Leave();
var newJoin = lateJoinGuest.JoinRoom("JKLMNPQR");
var newJoinCompletion = lateJoinRuntime.Module.PendingJoin!;
oldJoinCompletion.SetResult("ABCDEFGH");
await oldJoin;
Check(lateJoinGuest.Busy && !newJoin.IsCompleted && !lateJoinGuest.HasRoom && lateJoinGuest.Error is null,
    "A stale successful join cannot overwrite the new room or clear its Connecting state");
newJoinCompletion.SetResult("JKLMNPQR");
await newJoin;
await lateJoinGuest.OnConnected();
Check(lateJoinGuest.Connected && lateJoinGuest.RoomCode == "JKLMNPQR" && !lateJoinGuest.Busy && lateJoinGuest.Error is null,
    "Only the newest join attempt can establish the active room");

// Exercise two independent browser services using only their public actions and
// the exact serialized messages produced by the bridge. Seeding the engine is
// the sole test injection; all cards, chess moves, wins and rematches are real.
var matchHostRuntime = new FakeRuntime();
var matchGuestRuntime = new FakeRuntime();
await using var matchHost = new GameSession(matchHostRuntime, new FakeNavigation());
await using var matchGuest = new GameSession(matchGuestRuntime, new FakeNavigation());
await matchHost.CreateRoom();
typeof(GameSession).GetField("game", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
    .SetValue(matchHost, new UnoGame(42));
await matchGuest.JoinRoom(matchHost.RoomCode);
await matchGuest.OnConnected();
await matchHost.OnConnected();
int hostRead = 0, guestRead = 0;
async Task Relay()
{
    var messages = 0;
    while (hostRead < matchHostRuntime.Module.Sent.Count || guestRead < matchGuestRuntime.Module.Sent.Count)
    {
        if (++messages > 100) throw new Exception("Message relay entered a loop.");
        if (hostRead < matchHostRuntime.Module.Sent.Count)
            await matchGuest.OnMessage(matchHostRuntime.Module.Sent[hostRead++]);
        if (guestRead < matchGuestRuntime.Module.Sent.Count)
            await matchHost.OnMessage(matchGuestRuntime.Module.Sent[guestRead++]);
    }
}
await Relay();
var originalGameId = MessageGameId(matchHostRuntime.Module.Sent.Last());
var unchangedHost = JsonSerializer.Serialize(matchHost.View, options);
var unchangedGuest = JsonSerializer.Serialize(matchGuest.View, options);
var untouchedMessageCounts = (matchHostRuntime.Module.Sent.Count, matchGuestRuntime.Module.Sent.Count);
foreach (var payload in new[]
{
    "not-json", "[]", "null", "{\"type\":42}", new string('x', 65537),
    JsonSerializer.Serialize(new { version = 2, type = "action", gameId = originalGameId, action = new GameAction { Kind = "draw" } }, options),
    JsonSerializer.Serialize(new { version = 1, type = "unknown", gameId = originalGameId }, options),
    $"{{\"type\":\"action\",\"gameId\":\"{originalGameId}\",\"action\":{{\"kind\":\"play\",\"chosenColor\":\"not-a-color\"}}}}"
})
{
    await matchHost.OnMessage(payload);
    await matchGuest.OnMessage(payload);
}
Check(JsonSerializer.Serialize(matchHost.View, options) == unchangedHost && JsonSerializer.Serialize(matchGuest.View, options) == unchangedGuest,
    "Malformed, oversized and unsupported protocol payloads preserve both browser states");
Check((matchHostRuntime.Module.Sent.Count, matchGuestRuntime.Module.Sent.Count) == untouchedMessageCounts,
    "Ignored protocol payloads cannot generate response loops");

var actions = 0;
var guestActions = 0;
var guestChessMoves = 0;
var hostChessMoves = 0;
var everyStateSynchronized = true;
var guestWaitedForAcknowledgement = true;
while (matchHost.View!.Phase != "finished" && actions++ < 1000)
{
    var actor = matchHost.View.CurrentPlayer == 0 ? matchHost : matchGuest;
    var view = actor.View!;
    GameAction nextAction;
    if (view.Phase == "card")
    {
        var card = view.Hand.FirstOrDefault(c => Match(c, view));
        nextAction = card is null ? new GameAction { Kind = "draw" } : new GameAction { Kind = "play", CardId = card.Id, ChosenColor = CardColor.Red };
    }
    else
    {
        var move = view.LegalMoves.First();
        nextAction = new GameAction { Kind = "move", From = move.From, To = move.To, Promotion = move.Promotion };
        if (actor.IsHost) hostChessMoves++; else guestChessMoves++;
    }
    var previousRevision = matchHost.View.Revision;
    await actor.Submit(nextAction);
    if (!actor.IsHost)
    {
        guestActions++;
        guestWaitedForAcknowledgement &= actor.Busy && matchHost.View.Revision == previousRevision;
    }
    await Relay();
    if (actor.Error is not null) throw new Exception($"Legal action {actions} failed: {actor.Error}");
    everyStateSynchronized &= matchHost.View.Revision == previousRevision + 1 &&
        matchGuest.View!.Revision == matchHost.View.Revision && !matchGuest.Busy &&
        matchGuest.View.CurrentPlayer == matchHost.View.CurrentPlayer &&
        matchGuest.View.PlayerColors.SequenceEqual(matchHost.View.PlayerColors) &&
        matchGuest.View.Phase == matchHost.View.Phase &&
        matchGuest.View.PendingDrawCount == matchHost.View.PendingDrawCount &&
        matchGuest.View.HandCounts.SequenceEqual(matchHost.View.HandCounts) &&
        JsonSerializer.Serialize(matchGuest.View.Board, options) == JsonSerializer.Serialize(matchHost.View.Board, options);
}
Check(guestActions > 0 && guestChessMoves > 0 && hostChessMoves > 0, "Both browser services play legal cards and chess moves through the actual game engine");
Check(guestWaitedForAcknowledgement, "Guest commands wait for host validation instead of advancing the board locally");
Check(everyStateSynchronized, "Every accepted action advances one revision and synchronizes board, phase, turn, draw penalty and hand counts");
Check(actions <= 1000 && matchHost.View!.Phase == "finished" && matchHost.View.Winner is not null,
    $"A complete deterministic two-browser match reaches a win within the action bound ({actions} actions)");
Check(matchGuest.View!.Phase == "finished" && matchGuest.View.Winner == matchHost.View!.Winner && matchGuest.View.Result == matchHost.View.Result,
    "Winner and final result synchronize to the guest");

var finishedRevision = matchHost.View!.Revision;
await matchGuest.RequestRematch();
await Relay();
Check(matchHost.View.Phase == "finished" && matchGuest.View.Phase == "finished" && matchHost.View.Revision == finishedRevision &&
    MessageGameId(matchGuestRuntime.Module.Sent.Last()) == originalGameId,
    "One player's rematch request cannot reset the completed game");
await matchHost.RequestRematch();
await Relay();
var rematchGameId = MessageGameId(matchHostRuntime.Module.Sent.Last());
Check(rematchGameId != originalGameId && matchHost.View.Phase == "card" && matchGuest.View.Phase == "card" &&
    matchHost.View.Revision == 0 && matchGuest.View.Revision == 0 && matchHost.View.Winner is null && matchGuest.View.Winner is null,
    "Both rematch requests create a fresh synchronized game with a new identity");
Check(matchHost.View.Hand.Count == 5 && matchGuest.View.Hand.Count == 5 &&
    matchHost.View.HandCounts.SequenceEqual(new[] { 5, 5 }) && matchGuest.View.HandCounts.SequenceEqual(new[] { 5, 5 }) &&
    !matchHost.View.Hand.Select(c => c.Id).Intersect(matchGuest.View.Hand.Select(c => c.Id)).Any(),
    "Rematch deals five private, distinct cards to each player");
Check(matchHost.Seat == 0 && matchGuest.Seat == 1 &&
    matchHost.View.PlayerColors.SequenceEqual(matchGuest.View.PlayerColors) &&
    matchHost.View.CurrentPlayer == matchGuest.View.CurrentPlayer &&
    matchHost.View.PlayerColors[matchHost.View.CurrentPlayer] == PieceColor.White &&
    matchHost.View.PlayerColors.Distinct().Count() == 2,
    "Rematch synchronizes a fresh White-first assignment while preserving host and guest seats");
var rematchSnapshot = JsonSerializer.Serialize(matchHost.View, options);
await matchHost.OnMessage(JsonSerializer.Serialize(new { version = 1, type = "action", gameId = originalGameId, revision = 0, action = new GameAction { Kind = "draw" } }, options));
Check(JsonSerializer.Serialize(matchHost.View, options) == rematchSnapshot, "A delayed command from the previous game cannot change the rematch");

// A real seeded deal supplies a +2 -> +4 exchange. Only the initial engine is
// injected; the penalty, chess moves and private views travel over normal messages.
UnoGame? stackGame = null;
UnoCard? initialDrawTwo = null, guestDrawFour = null, invalidGuestCard = null, hostNumber = null;
for (var seed = 0; seed < 10000 && stackGame is null; seed++)
{
    var candidate = new UnoGame(seed);
    var candidateHost = candidate.ViewFor(0);
    var candidateGuest = candidate.ViewFor(1);
    if (candidateHost.CurrentPlayer != 0) continue;
    var drawTwo = candidateHost.Hand.FirstOrDefault(c => c.Kind == CardKind.DrawTwo && Match(c, candidateHost));
    var drawFour = candidateGuest.Hand.FirstOrDefault(c => c.Kind == CardKind.WildDrawFour);
    var ordinaryHost = candidateHost.Hand.FirstOrDefault(c => c.Kind == CardKind.Number && c.Number > 0);
    var ordinaryGuest = drawTwo is null ? null : candidateGuest.Hand.FirstOrDefault(c =>
        c.Kind is not (CardKind.DrawTwo or CardKind.WildDrawFour) && (c.Kind == CardKind.Wild || c.Color == drawTwo.Color));
    if (drawTwo is null || drawFour is null || ordinaryHost is null || ordinaryGuest is null) continue;
    stackGame = candidate; initialDrawTwo = drawTwo; guestDrawFour = drawFour;
    invalidGuestCard = ordinaryGuest; hostNumber = ordinaryHost;
}
if (stackGame is null) throw new Exception("Could not find the deterministic draw-stacking test deal.");
var stackHostRuntime = new FakeRuntime();
var stackGuestRuntime = new FakeRuntime();
await using var stackHost = new GameSession(stackHostRuntime, new FakeNavigation());
await using var stackGuest = new GameSession(stackGuestRuntime, new FakeNavigation());
await stackHost.CreateRoom();
typeof(GameSession).GetField("game", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
    .SetValue(stackHost, stackGame);
await stackGuest.JoinRoom(stackHost.RoomCode);
await stackGuest.OnConnected();
await stackHost.OnConnected();
int stackHostRead = 0, stackGuestRead = 0;
async Task RelayStack()
{
    var messages = 0;
    while (stackHostRead < stackHostRuntime.Module.Sent.Count || stackGuestRead < stackGuestRuntime.Module.Sent.Count)
    {
        if (++messages > 100) throw new Exception("Stacking relay entered a loop.");
        if (stackHostRead < stackHostRuntime.Module.Sent.Count)
            await stackGuest.OnMessage(stackHostRuntime.Module.Sent[stackHostRead++]);
        if (stackGuestRead < stackGuestRuntime.Module.Sent.Count)
            await stackHost.OnMessage(stackGuestRuntime.Module.Sent[stackGuestRead++]);
    }
}
async Task StackAction(GameSession actor, GameAction action)
{
    await actor.Submit(action);
    await RelayStack();
    if (actor.Error is not null) throw new Exception($"Stacking action failed: {actor.Error}");
}
await RelayStack();
await StackAction(stackHost, new GameAction { Kind = "play", CardId = initialDrawTwo!.Id });
Check(stackHost.View!.PendingDrawCount == 2 && stackGuest.View!.PendingDrawCount == 2 &&
    stackHost.View.Phase == "move" && stackHost.View.MovesRemaining == 1 && stackGuest.View.Hand.Count == 5,
    "Playing draw two publishes a pending penalty and one chess move without drawing opponent cards immediately");
Check(JsonDocument.Parse(stackHostRuntime.Module.Sent.Last()).RootElement.GetProperty("view").GetProperty("pendingDrawCount").GetInt32() == 2,
    "The production wire serializer includes the public pending draw total");
var firstStackMove = stackHost.View.LegalMoves.First();
await StackAction(stackHost, new GameAction { Kind = "move", From = firstStackMove.From, To = firstStackMove.To, Promotion = firstStackMove.Promotion });
Check(stackHost.View.CurrentPlayer == 1 && stackGuest.View!.Phase == "card" && stackGuest.View.PendingDrawCount == 2,
    "The opponent receives the pending draw penalty after the actor's chess move");
var beforeInvalidHost = JsonSerializer.Serialize(stackHost.View, options);
var beforeInvalidGuest = JsonSerializer.Serialize(stackGuest.View, options);
await stackGuest.Submit(new GameAction { Kind = "play", CardId = invalidGuestCard!.Id, ChosenColor = CardColor.Red });
await RelayStack();
Check(stackGuest.Error is not null && !stackGuest.Busy &&
    JsonSerializer.Serialize(stackHost.View, options) == beforeInvalidHost && JsonSerializer.Serialize(stackGuest.View, options) == beforeInvalidGuest,
    "A matching ordinary card cannot evade a pending penalty and rejection preserves both browser states");
await StackAction(stackGuest, new GameAction { Kind = "play", CardId = guestDrawFour!.Id, ChosenColor = hostNumber!.Color });
Check(stackHost.View.PendingDrawCount == 6 && stackGuest.View!.PendingDrawCount == 6 &&
    stackHost.View.Hand.Count == 4 && stackGuest.View.Hand.Count == 4 && stackGuest.View.MovesRemaining == 1,
    "A guest draw four stacks to six publicly while both players retain private hands");
var secondStackMove = stackGuest.View!.LegalMoves.First();
await StackAction(stackGuest, new GameAction { Kind = "move", From = secondStackMove.From, To = secondStackMove.To, Promotion = secondStackMove.Promotion });
var boardBeforePenalty = JsonSerializer.Serialize(stackHost.View.Board, options);
var guestHandBeforePenalty = JsonSerializer.Serialize(stackGuest.View.Hand, options);
var penaltyRevision = stackHost.View.Revision;
await StackAction(stackHost, new GameAction { Kind = "draw" });
Check(stackHost.View.PendingDrawCount == 0 && stackGuest.View.PendingDrawCount == 0 &&
    stackHost.View.Revision == penaltyRevision + 1 && stackGuest.View.Revision == stackHost.View.Revision &&
    stackHost.View.Hand.Count == 10 && stackGuest.View.HandCounts[0] == 10 && stackHost.View.CurrentPlayer == 0 &&
    stackGuest.View.CurrentPlayer == 0 && stackHost.View.Phase == "card" && stackGuest.View.Phase == "card" && stackHost.View.MovesRemaining == 0,
    "Accepting the stacked penalty draws six, clears it and preserves the recipient's normal card turn");
Check(JsonSerializer.Serialize(stackHost.View.Board, options) == boardBeforePenalty &&
    JsonSerializer.Serialize(stackGuest.View.Hand, options) == guestHandBeforePenalty &&
    !stackHost.View.Hand.Select(c => c.Id).Intersect(stackGuest.View.Hand.Select(c => c.Id)).Any() &&
    !stackHostRuntime.Module.Sent.Last().Contains("drawPile", StringComparison.OrdinalIgnoreCase),
    "Penalty acceptance leaves the board unchanged and exposes only the recipient's hand count to the opponent");
await StackAction(stackHost, new GameAction { Kind = "play", CardId = hostNumber.Id });
Check(stackHost.View.PendingDrawCount == 0 && stackGuest.View.PendingDrawCount == 0 && stackHost.View.CurrentPlayer == 0 &&
    stackHost.View.Phase == "move" && stackHost.View.MovesRemaining == hostNumber.Number && stackGuest.View.TopCard.Id == hostNumber.Id,
    "After accepting a penalty the recipient can play a normal card and receive its chess moves");

// Use a real deal so each player's move budget comes from their own card.
UnoGame? sequenceGame = null;
UnoCard? hostThree = null, guestTwo = null;
for (var seed = 0; seed < 10000 && sequenceGame is null; seed++)
{
    var candidate = new UnoGame(seed);
    var candidateHost = candidate.ViewFor(0);
    if (candidateHost.CurrentPlayer != 0) continue;
    var three = candidateHost.Hand.FirstOrDefault(c => c.Kind == CardKind.Number && c.Number == 3 && Match(c, candidateHost));
    var two = three is null ? null : candidate.ViewFor(1).Hand.FirstOrDefault(c =>
        c.Kind == CardKind.Number && c.Number == 2 && c.Color == three.Color);
    if (three is null || two is null) continue;
    sequenceGame = candidate; hostThree = three; guestTwo = two;
}
if (sequenceGame is null) throw new Exception("Could not find the deterministic number-3/number-2 test deal.");
var sequenceHostRuntime = new FakeRuntime();
var sequenceGuestRuntime = new FakeRuntime();
await using var sequenceHost = new GameSession(sequenceHostRuntime, new FakeNavigation());
await using var sequenceGuest = new GameSession(sequenceGuestRuntime, new FakeNavigation());
await sequenceHost.CreateRoom();
typeof(GameSession).GetField("game", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
    .SetValue(sequenceHost, sequenceGame);
await sequenceGuest.JoinRoom(sequenceHost.RoomCode);
await sequenceGuest.OnConnected();
await sequenceHost.OnConnected();
int sequenceHostRead = 0, sequenceGuestRead = 0;
async Task RelaySequence()
{
    var messages = 0;
    while (sequenceHostRead < sequenceHostRuntime.Module.Sent.Count || sequenceGuestRead < sequenceGuestRuntime.Module.Sent.Count)
    {
        if (++messages > 100) throw new Exception("Move sequence relay entered a loop.");
        if (sequenceHostRead < sequenceHostRuntime.Module.Sent.Count)
            await sequenceGuest.OnMessage(sequenceHostRuntime.Module.Sent[sequenceHostRead++]);
        if (sequenceGuestRead < sequenceGuestRuntime.Module.Sent.Count)
            await sequenceHost.OnMessage(sequenceGuestRuntime.Module.Sent[sequenceGuestRead++]);
    }
}
async Task SequenceAction(GameSession actor, GameAction action)
{
    await actor.Submit(action);
    await RelaySequence();
    if (actor.Error is not null) throw new Exception($"Move sequence action failed: {actor.Error}");
}
async Task CheckSequence(int player, string phase, int moves, string step)
{
    var hostView = sequenceHost.View!;
    var guestView = sequenceGuest.View!;
    var waiting = player == 0 ? sequenceGuest : sequenceHost;
    var acting = player == 0 ? sequenceHost : sequenceGuest;
    Check(hostView.CurrentPlayer == player && guestView.CurrentPlayer == player &&
        hostView.Phase == phase && guestView.Phase == phase &&
        hostView.MovesRemaining == moves && guestView.MovesRemaining == moves &&
        hostView.Revision == guestView.Revision && hostView.HandCounts.SequenceEqual(guestView.HandCounts) &&
        JsonSerializer.Serialize(hostView.Board, options) == JsonSerializer.Serialize(guestView.Board, options),
        $"{step}: both browsers agree on the active player's {moves} remaining moves");
    Check(waiting.View!.LegalMoves.Count == 0 && (phase != "move" || acting.View!.LegalMoves.Count > 0),
        $"{step}: only the active player receives legal chess moves");
    var savedHost = JsonSerializer.Serialize(hostView, options);
    var savedGuest = JsonSerializer.Serialize(guestView, options);
    var savedCounts = (sequenceHostRuntime.Module.Sent.Count, sequenceGuestRuntime.Module.Sent.Count);
    foreach (var action in new[]
    {
        new GameAction { Kind = "play", CardId = waiting.View.Hand[0].Id },
        new GameAction { Kind = "draw" },
        new GameAction { Kind = "move", From = player == 0 ? 8 : 48, To = player == 0 ? 16 : 40 }
    })
    {
        await waiting.Submit(action);
        await RelaySequence();
        if (waiting.Error != "Wait for your turn." || waiting.Busy ||
            JsonSerializer.Serialize(sequenceHost.View, options) != savedHost ||
            JsonSerializer.Serialize(sequenceGuest.View, options) != savedGuest ||
            (sequenceHostRuntime.Module.Sent.Count, sequenceGuestRuntime.Module.Sent.Count) != savedCounts)
            throw new Exception($"{step}: waiting player changed state or sent an out-of-turn {action.Kind} action.");
    }
    Check(true, $"{step}: waiting player's play, draw and move preserve both states, budgets and hands");
}
await RelaySequence();
await CheckSequence(0, "card", 0, "Initial card turn");
await SequenceAction(sequenceHost, new GameAction { Kind = "play", CardId = hostThree!.Id });
await CheckSequence(0, "move", 3, "Host plays number 3");
var sequenceSavedHost = JsonSerializer.Serialize(sequenceHost.View, options);
var sequenceSavedGuest = JsonSerializer.Serialize(sequenceGuest.View, options);
foreach (var action in new[]
{
    new GameAction { Kind = "play", CardId = guestTwo!.Id },
    new GameAction { Kind = "draw" },
    new GameAction { Kind = "move", From = 8, To = 16 },
    new GameAction { Kind = "move", From = 48, To = 40 }
})
{
    await sequenceHost.OnMessage(JsonSerializer.Serialize(new
    {
        version = 1, type = "action", gameId = MessageGameId(sequenceHostRuntime.Module.Sent.Last()),
        revision = sequenceHost.View!.Revision, action
    }, options));
    await RelaySequence();
    Check(sequenceGuest.Error == "Wait for your turn." && !sequenceGuest.Busy &&
        JsonSerializer.Serialize(sequenceHost.View, options) == sequenceSavedHost &&
        JsonSerializer.Serialize(sequenceGuest.View, options) == sequenceSavedGuest,
        $"Host rejects out-of-turn guest wire {action.Kind} ({action.From}-{action.To}) without changing either state");
}
for (var move = 0; move < 3; move++)
{
    await SequenceAction(sequenceHost, new GameAction { Kind = "move", From = 48 + move, To = 40 + move });
    await CheckSequence(move < 2 ? 0 : 1, move < 2 ? "move" : "card", 2 - move, $"Host chess move {move + 1}");
}
var beforeGuestCardHost = JsonSerializer.Serialize(sequenceHost.View, options);
var beforeGuestCardGuest = JsonSerializer.Serialize(sequenceGuest.View, options);
await sequenceGuest.Submit(new GameAction { Kind = "move", From = 8, To = 16 });
await RelaySequence();
Check(sequenceGuest.Error is not null && !sequenceGuest.Busy &&
    JsonSerializer.Serialize(sequenceHost.View, options) == beforeGuestCardHost &&
    JsonSerializer.Serialize(sequenceGuest.View, options) == beforeGuestCardGuest,
    "Guest cannot inherit the host's moves or move before playing its own card");
await SequenceAction(sequenceGuest, new GameAction { Kind = "play", CardId = guestTwo!.Id });
await CheckSequence(1, "move", 2, "Guest plays its own number 2");
Check(sequenceHost.View!.Hand.Count == 4 && sequenceGuest.View!.Hand.Count == 4 &&
    sequenceHost.View.TopCard.Id == guestTwo.Id && sequenceGuest.View.TopCard.Id == guestTwo.Id,
    "Each player's hand loses exactly its own played card during the number-3/number-2 exchange");
for (var move = 0; move < 2; move++)
{
    await SequenceAction(sequenceGuest, new GameAction { Kind = "move", From = 8 + move, To = 16 + move });
    await CheckSequence(move == 0 ? 1 : 0, move == 0 ? "move" : "card", 1 - move, $"Guest chess move {move + 1}");
}

// Exercise the opposite army assignment through real session messages. The guest
// opens with two White moves; the host then reverses armies without swapping hands.
var guestWhiteGame = FindGame((hostView, guestView) =>
    guestView.CurrentPlayer == 1 && guestView.Hand.Any(card =>
        card.Kind == CardKind.Number && card.Number == 2 && Match(card, guestView) &&
        hostView.Hand.Any(reply => reply.Kind == CardKind.Reverse && reply.Color == card.Color)));
var guestWhiteInitial = guestWhiteGame.ViewFor(1);
var openingTwo = guestWhiteInitial.Hand.First(card => card.Kind == CardKind.Number && card.Number == 2 && Match(card, guestWhiteInitial) &&
    guestWhiteGame.ViewFor(0).Hand.Any(reply => reply.Kind == CardKind.Reverse && reply.Color == card.Color));
var hostReverse = guestWhiteGame.ViewFor(0).Hand.First(card => card.Kind == CardKind.Reverse && card.Color == openingTwo.Color);
var colorsHostRuntime = new FakeRuntime();
var colorsGuestRuntime = new FakeRuntime();
await using var colorsHost = new GameSession(colorsHostRuntime, new FakeNavigation());
await using var colorsGuest = new GameSession(colorsGuestRuntime, new FakeNavigation());
await colorsHost.CreateRoom();
SetSessionGame(colorsHost, guestWhiteGame);
await colorsGuest.JoinRoom(colorsHost.RoomCode);
await colorsGuest.OnConnected();
await colorsHost.OnConnected();
int colorsHostRead = 0, colorsGuestRead = 0;
async Task RelayColors()
{
    var messages = 0;
    while (colorsHostRead < colorsHostRuntime.Module.Sent.Count || colorsGuestRead < colorsGuestRuntime.Module.Sent.Count)
    {
        if (++messages > 100) throw new Exception("Army assignment relay entered a loop.");
        if (colorsHostRead < colorsHostRuntime.Module.Sent.Count)
            await colorsGuest.OnMessage(colorsHostRuntime.Module.Sent[colorsHostRead++]);
        if (colorsGuestRead < colorsGuestRuntime.Module.Sent.Count)
            await colorsHost.OnMessage(colorsGuestRuntime.Module.Sent[colorsGuestRead++]);
    }
}
async Task ColorsAction(GameSession actor, GameAction action)
{
    await actor.Submit(action);
    await RelayColors();
    if (actor.Error is not null) throw new Exception($"Army assignment action failed: {actor.Error}");
}
async Task RejectHostDuringGuestTurn(string step)
{
    var savedHost = JsonSerializer.Serialize(colorsHost.View, options);
    var savedGuest = JsonSerializer.Serialize(colorsGuest.View, options);
    var savedMessages = (colorsHostRuntime.Module.Sent.Count, colorsGuestRuntime.Module.Sent.Count);
    foreach (var action in new[]
    {
        new GameAction { Kind = "play", CardId = hostReverse.Id },
        new GameAction { Kind = "draw" },
        new GameAction { Kind = "move", From = 8, To = 16 },
        new GameAction { Kind = "move", From = 48, To = 40 }
    })
    {
        await colorsHost.Submit(action);
        await RelayColors();
        if (colorsHost.Error != "Wait for your turn." || colorsHost.Busy ||
            JsonSerializer.Serialize(colorsHost.View, options) != savedHost ||
            JsonSerializer.Serialize(colorsGuest.View, options) != savedGuest ||
            (colorsHostRuntime.Module.Sent.Count, colorsGuestRuntime.Module.Sent.Count) != savedMessages)
            throw new Exception($"{step}: host acted while the guest's sequence was active.");
    }
    Check(true, $"{step}: the host cannot play, draw or move either army during the guest's turn");
}
await RelayColors();
Check(colorsHost.IsHost && !colorsGuest.IsHost && colorsHost.Seat == 0 && colorsGuest.Seat == 1 &&
    colorsHost.View!.CurrentPlayer == 1 && colorsGuest.View!.CurrentPlayer == 1 &&
    colorsHost.View.PlayerColors.SequenceEqual(new[] { PieceColor.Black, PieceColor.White }) &&
    colorsGuest.View.PlayerColors.SequenceEqual(colorsHost.View.PlayerColors),
    "A guest assigned White starts the game while the host remains the authoritative seat zero");
await RejectHostDuringGuestTurn("Guest White opening card turn");
await ColorsAction(colorsGuest, new GameAction { Kind = "play", CardId = openingTwo.Id });
Check(colorsGuest.View!.MovesRemaining == 2 && colorsHost.View!.MovesRemaining == 2 &&
    colorsGuest.View.LegalMoves.Count > 0 && colorsGuest.View.LegalMoves.All(move => colorsGuest.View.Board[move.From]?.Color == PieceColor.White) &&
    colorsHost.View.LegalMoves.Count == 0,
    "Only the guest receives White's legal moves and the opening card's two-move allowance");
await RejectHostDuringGuestTurn("Guest White two-move sequence");
var beforeWrongArmy = JsonSerializer.Serialize(colorsGuest.View, options);
await colorsGuest.Submit(new GameAction { Kind = "move", From = 8, To = 16 });
await RelayColors();
Check(colorsGuest.Error is not null && !colorsGuest.Busy && JsonSerializer.Serialize(colorsGuest.View, options) == beforeWrongArmy,
    "A guest assigned White cannot move a Black pawn even during its own sequence");
await ColorsAction(colorsGuest, new GameAction { Kind = "move", From = 48, To = 40 });
Check(colorsGuest.View!.CurrentPlayer == 1 && colorsHost.View!.CurrentPlayer == 1 &&
    colorsGuest.View.MovesRemaining == 1 && colorsHost.View.MovesRemaining == 1,
    "The guest retains the turn and one remaining move after its first White move");
await RejectHostDuringGuestTurn("Guest White remaining move");
await ColorsAction(colorsGuest, new GameAction { Kind = "move", From = 49, To = 41 });
Check(colorsHost.View!.CurrentPlayer == 0 && colorsGuest.View!.CurrentPlayer == 0 &&
    colorsHost.View.Phase == "card" && colorsGuest.View.Phase == "card" && colorsHost.View.MovesRemaining == 0,
    "The host's card turn begins only after both guest White moves are complete");
var guestHandBeforeReverse = JsonSerializer.Serialize(colorsGuest.View.Hand, options);
var expectedHostHand = colorsHost.View.Hand.Where(card => card.Id != hostReverse.Id).Select(card => card.Id).ToArray();
var boardBeforeReverse = JsonSerializer.Serialize(colorsHost.View.Board, options);
await ColorsAction(colorsHost, new GameAction { Kind = "play", CardId = hostReverse.Id });
Check(colorsHost.Seat == 0 && colorsGuest.Seat == 1 && colorsHost.View!.CurrentPlayer == 0 && colorsGuest.View!.CurrentPlayer == 0 &&
    colorsHost.View.PlayerColors.SequenceEqual(new[] { PieceColor.White, PieceColor.Black }) &&
    colorsGuest.View.PlayerColors.SequenceEqual(colorsHost.View.PlayerColors) && colorsHost.View.MovesRemaining == 1,
    "Reverse swaps assigned armies in both views without changing seats or transferring the acting turn");
Check(JsonSerializer.Serialize(colorsGuest.View.Hand, options) == guestHandBeforeReverse &&
    colorsHost.View.Hand.Select(card => card.Id).SequenceEqual(expectedHostHand) &&
    !colorsHost.View.Hand.Select(card => card.Id).Intersect(colorsGuest.View.Hand.Select(card => card.Id)).Any() &&
    JsonSerializer.Serialize(colorsHost.View.Board, options) == boardBeforeReverse,
    "Reverse preserves both private hands and physical board positions while consuming only the played card");
Check(colorsHost.View.LegalMoves.Count > 0 &&
    colorsHost.View.LegalMoves.All(move => colorsHost.View.Board[move.From]?.Color == PieceColor.White) && colorsGuest.View.LegalMoves.Count == 0,
    "After Reverse the host can move its new White army while the guest has no legal moves");
var reverseMove = colorsHost.View.LegalMoves.First();
await ColorsAction(colorsHost, new GameAction { Kind = "move", From = reverseMove.From, To = reverseMove.To, Promotion = reverseMove.Promotion });
Check(colorsHost.View.CurrentPlayer == 1 && colorsGuest.View.CurrentPlayer == 1 && colorsGuest.View.PlayerColors[1] == PieceColor.Black &&
    colorsHost.View.Revision == colorsGuest.View.Revision && colorsGuest.View.Phase == "card",
    "After the Reverse move, the guest keeps its own seat and receives the next turn with Black");

// Reach the reported blocked-pawn position through a legal final White move.
// Only the starting board is injected; the number card, move, draw result and
// rematch use the real service and its production serialized messages.
var stalemateGame = FindGame((hostView, _) => hostView.CurrentPlayer == 0 &&
    hostView.Hand.Any(card => card.Kind == CardKind.Number && card.Number == 1 && Match(card, hostView)));
var stalemateHostInitial = stalemateGame.ViewFor(0);
var stalemateOne = stalemateHostInitial.Hand.First(card => card.Kind == CardKind.Number && card.Number == 1 && Match(card, stalemateHostInitial));
var positionField = typeof(UnoGame).GetField("_position", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
var beforeStalematePosition = positionField.FieldType.GetMethod("FromFen", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
    .Invoke(null, ["8/8/4N3/4p3/6P1/3BP3/P1P4P/8 w - - 0 1"]);
positionField.SetValue(stalemateGame, beforeStalematePosition);
var stalemateHostRuntime = new FakeRuntime();
var stalemateGuestRuntime = new FakeRuntime();
await using var stalemateHost = new GameSession(stalemateHostRuntime, new FakeNavigation());
await using var stalemateGuest = new GameSession(stalemateGuestRuntime, new FakeNavigation());
await stalemateHost.CreateRoom();
SetSessionGame(stalemateHost, stalemateGame);
await stalemateGuest.JoinRoom(stalemateHost.RoomCode);
await stalemateGuest.OnConnected();
await stalemateHost.OnConnected();
int stalemateHostRead = 0, stalemateGuestRead = 0;
async Task RelayStalemate()
{
    var messages = 0;
    while (stalemateHostRead < stalemateHostRuntime.Module.Sent.Count || stalemateGuestRead < stalemateGuestRuntime.Module.Sent.Count)
    {
        if (++messages > 100) throw new Exception("Stalemate relay entered a loop.");
        if (stalemateHostRead < stalemateHostRuntime.Module.Sent.Count)
            await stalemateGuest.OnMessage(stalemateHostRuntime.Module.Sent[stalemateHostRead++]);
        if (stalemateGuestRead < stalemateGuestRuntime.Module.Sent.Count)
            await stalemateHost.OnMessage(stalemateGuestRuntime.Module.Sent[stalemateGuestRead++]);
    }
}
await RelayStalemate();
var stalemateGameId = MessageGameId(stalemateHostRuntime.Module.Sent.Last());
await stalemateHost.Submit(new GameAction { Kind = "play", CardId = stalemateOne.Id });
await RelayStalemate();
Check(stalemateHost.View!.Phase == "move" && stalemateHost.View.MovesRemaining == 1 &&
    stalemateHost.View.LegalMoves.Any(move => move.From == 44 && move.To == 36) && stalemateGuest.View!.Phase == "move",
    "The stalemate setup grants White one legal e3-e4 move through its number card");
await stalemateHost.Submit(new GameAction { Kind = "move", From = 44, To = 36 });
await RelayStalemate();
Check(stalemateHost.Error is null && stalemateGuest.Error is null &&
    stalemateHost.View.Phase == "finished" && stalemateGuest.View!.Phase == "finished" &&
    stalemateHost.View.Winner is null && stalemateGuest.View.Winner is null &&
    stalemateHost.View.Result?.Contains("stalemate", StringComparison.OrdinalIgnoreCase) == true &&
    stalemateGuest.View.Result == stalemateHost.View.Result && stalemateGuest.View.Revision == stalemateHost.View.Revision,
    "Blocking Black's final pawn publishes the same finished stalemate draw to both browsers");
Check(stalemateHost.View.Board[28] is { Color: PieceColor.Black, Kind: PieceKind.Pawn } &&
    stalemateHost.View.Board[36] is { Color: PieceColor.White, Kind: PieceKind.Pawn } &&
    stalemateHost.View.Board.Count(piece => piece?.Color == PieceColor.Black) == 1 &&
    stalemateHost.View.MovesRemaining == 0 && stalemateGuest.View!.MovesRemaining == 0 &&
    stalemateHost.View.LegalMoves.Count == 0 && stalemateGuest.View.LegalMoves.Count == 0,
    "The stalemate preserves Black's uncaptured e5 pawn and clears both move allowances");
var finishedStalemateHost = JsonSerializer.Serialize(stalemateHost.View, options);
var finishedStalemateGuest = JsonSerializer.Serialize(stalemateGuest.View, options);
foreach (var actor in new[] { stalemateHost, stalemateGuest })
{
    foreach (var action in new[]
    {
        new GameAction { Kind = "play", CardId = actor.View!.Hand[0].Id },
        new GameAction { Kind = "draw" },
        new GameAction { Kind = "move", From = 28, To = 36 }
    })
    {
        await actor.Submit(action);
        await RelayStalemate();
        if (actor.Error is null || actor.Busy ||
            JsonSerializer.Serialize(stalemateHost.View, options) != finishedStalemateHost ||
            JsonSerializer.Serialize(stalemateGuest.View, options) != finishedStalemateGuest)
            throw new Exception($"A post-stalemate {action.Kind} changed the finished match.");
    }
}
Check(true, "Neither player can play a card, draw or move after the synchronized stalemate");
await stalemateGuest.RequestRematch();
await RelayStalemate();
Check(stalemateHost.View.Phase == "finished" && stalemateGuest.View!.Phase == "finished" &&
    MessageGameId(stalemateHostRuntime.Module.Sent.Last()) == stalemateGameId,
    "A stalemate remains final until both players request a rematch");
await stalemateHost.RequestRematch();
await RelayStalemate();
Check(MessageGameId(stalemateHostRuntime.Module.Sent.Last()) != stalemateGameId &&
    stalemateHost.View.Phase == "card" && stalemateGuest.View!.Phase == "card" &&
    stalemateHost.View.Revision == 0 && stalemateGuest.View.Revision == 0 &&
    stalemateHost.View.Winner is null && stalemateGuest.View.Winner is null &&
    stalemateHost.View.Result is null && stalemateGuest.View.Result is null &&
    stalemateHost.View.PlayerColors.SequenceEqual(stalemateGuest.View.PlayerColors) &&
    stalemateHost.View.CurrentPlayer == stalemateGuest.View.CurrentPlayer &&
    stalemateHost.View.PlayerColors[stalemateHost.View.CurrentPlayer] == PieceColor.White &&
    stalemateHost.View.HandCounts.SequenceEqual(new[] { 5, 5 }) && stalemateGuest.View.HandCounts.SequenceEqual(new[] { 5, 5 }) &&
    stalemateHost.View.Board.Count(piece => piece is not null) == 32 && stalemateHost.Seat == 0 && stalemateGuest.Seat == 1,
    "Mutual rematch after stalemate deals fresh hands and synchronizes a new White-first army assignment");
Console.WriteLine($"{passed} session checks passed.");

static void SetSessionGame(GameSession session, UnoGame game) =>
    typeof(GameSession).GetField("game", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(session, game);
static UnoGame FindGame(Func<GameView, GameView, bool> matches)
{
    for (var seed = 0; seed < 10000; seed++)
    {
        var game = new UnoGame(seed);
        if (matches(game.ViewFor(0), game.ViewFor(1))) return game;
    }
    throw new Exception("Could not find a deterministic deal with the requested army assignment and cards.");
}
static bool Match(UnoCard card, GameView view) =>
    (view.PendingDrawCount == 0 || card.Kind is CardKind.DrawTwo or CardKind.WildDrawFour) &&
    (card.Kind is CardKind.Wild or CardKind.WildDrawFour || card.Color == view.ActiveColor ||
        (card.Kind == CardKind.Number && view.TopCard.Kind == CardKind.Number && card.Number == view.TopCard.Number) ||
        (card.Kind != CardKind.Number && card.Kind == view.TopCard.Kind));
static string MessageGameId(string json)
{
    using var document = JsonDocument.Parse(json);
    return document.RootElement.GetProperty("gameId").GetString()!;
}
sealed class FakeNavigation : NavigationManager
{
    public FakeNavigation() => Initialize("https://example.test/UnoChess/", "https://example.test/UnoChess/");
    protected override void NavigateToCore(string uri, bool forceLoad) { }
}
sealed class FakeRuntime : IJSRuntime
{
    public FakeModule Module { get; } = new();
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => new((TValue)(object)Module);
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<TValue>(identifier, args);
}
sealed class FakeModule : IJSObjectReference
{
    public List<string> Sent { get; } = [];
    public bool DelayCreate { get; set; }
    public bool DelayJoin { get; set; }
    public bool CancelPendingOnClose { get; set; } = true;
    public string? JoinFailure { get; set; }
    public int JoinCalls { get; private set; }
    public TaskCompletionSource<string>? PendingJoin { get; private set; }
    private TaskCompletionSource<string>? pending;
    public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
    {
        if (identifier == "create")
        {
            if (DelayCreate) { pending = new(); return (TValue)(object)await pending.Task; }
            return (TValue)(object)"ABCDEFGH";
        }
        if (identifier == "join")
        {
            JoinCalls++;
            if (JoinFailure is not null) throw new JSException(JoinFailure);
            if (DelayJoin)
            {
                PendingJoin = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return (TValue)(object)await PendingJoin.Task;
            }
            return (TValue)(object)(args![1] as string)!;
        }
        if (identifier == "send") Sent.Add((string)args![0]!);
        if (identifier == "close" && CancelPendingOnClose)
        {
            pending?.TrySetException(new JSException("Connection cancelled."));
            PendingJoin?.TrySetException(new JSException("Connection cancelled."));
        }
        return default!;
    }
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

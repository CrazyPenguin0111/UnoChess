using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using UnoChess.Core;

namespace UnoChess.Web.Services;

/// <summary>The host owns the engine; guests receive only their own hand and public state.</summary>
public sealed partial class GameSession(IJSRuntime js, NavigationManager navigation) : IAsyncDisposable
{
    private IJSObjectReference? module;
    private DotNetObjectReference<GameSession>? reference;
    private UnoGame? game;
    private string gameId = "";
    private bool localRematch, remoteRematch;
    private int sessionGeneration;
    private CancellationTokenSource? commandTimeout;
    public event Action? Changed;
    public GameView? View { get; private set; }
    public int Seat { get; private set; }
    public string RoomCode { get; private set; } = "";
    public string Status { get; private set; } = "Create or join a game.";
    public string? Error { get; private set; }
    public bool Connected { get; private set; }
    public bool IsLocal { get; private set; }
    public bool Busy { get; private set; }
    public bool IsHost { get; private set; }
    public bool HasRoom => RoomCode.Length > 0;

    private async Task<IJSObjectReference> Module()
    {
        reference ??= DotNetObjectReference.Create(this);
        return module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/rooms.js?v=2");
    }

    public async Task CreateRoom()
    {
        if (Busy) return;
        var generation = await ResetSession();
        if (generation != sessionGeneration) return;
        Busy = true;
        IsHost = true;
        Seat = 0;
        Status = "Creating your room…";
        Changed?.Invoke();
        try
        {
            game = new UnoGame();
            gameId = Guid.NewGuid().ToString("N");
            var bridge = await Module();
            if (generation != sessionGeneration) return;
            var code = await bridge.InvokeAsync<string>("create", reference);
            if (generation != sessionGeneration) return;
            RoomCode = code;
            Status = "Room ready. Share the code with a friend.";
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        { if (generation == sessionGeneration) { Error = CleanError(ex); Status = "Could not create a room."; } }
        finally { if (generation == sessionGeneration) { Busy = false; Changed?.Invoke(); } }
    }

    public async Task JoinRoom(string code)
    {
        if (Busy) return;
        var normalized = code.Trim().ToUpperInvariant().Replace(" ", "").Replace("-", "");
        if (normalized.Length != 8 || normalized.Any(c => !"ABCDEFGHJKLMNPQRSTUVWXYZ23456789".Contains(c)))
        { Error = "Enter the eight-character room code."; Changed?.Invoke(); return; }
        var generation = await ResetSession();
        if (generation != sessionGeneration) return;
        Busy = true;
        Seat = 1;
        Status = "Connecting to your friend…";
        Changed?.Invoke();
        try
        {
            var bridge = await Module();
            if (generation != sessionGeneration) return;
            var joinedCode = await bridge.InvokeAsync<string>("join", reference, normalized);
            if (generation != sessionGeneration) return;
            RoomCode = joinedCode;
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        { if (generation == sessionGeneration) { Error = CleanError(ex); Status = "Could not join this room."; } }
        finally { if (generation == sessionGeneration) { Busy = false; Changed?.Invoke(); } }
    }

    public async Task StartLocal()
    {
        var generation = await ResetSession();
        if (generation != sessionGeneration) return;
        IsLocal = true;
        Connected = true;
        IsHost = true;
        game = new UnoGame();
        gameId = Guid.NewGuid().ToString("N");
        UpdateView();
        Status = "Pass and play. Keep your hand hidden from your opponent.";
        Changed?.Invoke();
    }

    public async Task Submit(GameAction action)
    {
        if (Busy || View is null || !Connected) return;
        if (View.CurrentPlayer != Seat)
        {
            Error = "Wait for your turn.";
            Changed?.Invoke();
            return;
        }
        Error = null;
        if (IsHost)
        {
            var result = game!.Apply(Seat, action);
            if (!result.Success) Error = result.Error;
            else { UpdateView(); await SendState(); }
        }
        else
        {
            Busy = true;
            await Send(new NetworkMessage { Type = "action", GameId = gameId, Revision = View.Revision, Action = action });
            if (Connected)
            {
                commandTimeout?.Cancel();
                commandTimeout = new CancellationTokenSource();
                _ = WatchCommand(commandTimeout.Token);
            }
        }
        Changed?.Invoke();
    }

    private async Task WatchCommand(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token);
            if (!token.IsCancellationRequested && Busy)
            {
                Busy = false;
                Error = "No response from the host. The connection may have been interrupted.";
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
    }

    [JSInvokable]
    public async Task OnConnected()
    {
        Connected = true;
        Error = null;
        Busy = false;
        Status = "Connected.";
        if (IsHost) { UpdateView(); await SendState(); }
        Changed?.Invoke();
    }

    [JSInvokable]
    public async Task OnMessage(string json)
    {
        if (!Connected || json.Length > 65536) return;
        NetworkMessage? message;
        try { message = JsonSerializer.Deserialize(json, WireJsonContext.Default.NetworkMessage); }
        catch (JsonException) { return; }
        if (message is null || message.Version != 1) return;
        if (IsHost)
        {
            if (game is null || message.GameId != gameId) return;
            if (message.Type == "action" && message.Action is not null)
            {
                // Seat is assigned by the connection, never supplied by the guest.
                var error = message.Revision != View!.Revision
                    ? "The position changed. Please try your move again."
                    : game.Apply(1, message.Action).Error;
                UpdateView();
                await SendState(error);
            }
            else if (message.Type == "rematch" && View?.Phase == "finished")
            {
                remoteRematch = true;
                Status = "Your friend wants a rematch.";
                await MaybeRematch();
            }
        }
        else if (message.Type == "state" && message.View is not null)
        {
            if (message.GameId == gameId && View is not null && message.View.Revision < View.Revision) return;
            if (message.GameId != gameId) { localRematch = false; remoteRematch = false; }
            gameId = message.GameId;
            View = message.View;
            Busy = false;
            commandTimeout?.Cancel();
            Error = message.Error;
            Status = View.Phase == "finished" ? View.Result ?? "Game over." : "Connected.";
        }
        else if (!IsHost && message.Type == "rematch" && View?.Phase == "finished")
        {
            remoteRematch = true;
            Status = "Your friend wants a rematch.";
        }
        Changed?.Invoke();
    }

    [JSInvokable]
    public Task OnDisconnected()
    {
        Connected = false;
        Busy = false;
        commandTimeout?.Cancel();
        Status = "Opponent disconnected. The match is paused.";
        Error ??= "This room has ended. Leave and create a new room to play again. Keep both tabs open during a match.";
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnNetworkError(string message)
    {
        Error = message;
        Connected = false;
        Busy = false;
        commandTimeout?.Cancel();
        Status = "Connection unavailable.";
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public async Task RequestRematch()
    {
        if (View?.Phase != "finished" || !Connected) return;
        if (IsLocal) { await StartLocal(); return; }
        localRematch = true;
        Status = "Rematch requested. Waiting for your friend…";
        await Send(new NetworkMessage { Type = "rematch", GameId = gameId });
        if (IsHost) await MaybeRematch();
        Changed?.Invoke();
    }

    private async Task MaybeRematch()
    {
        if (!localRematch || !remoteRematch) return;
        game = new UnoGame();
        gameId = Guid.NewGuid().ToString("N");
        localRematch = remoteRematch = false;
        Status = "New game started.";
        UpdateView();
        await SendState();
    }

    private void UpdateView()
    {
        if (game is null) return;
        if (IsLocal) Seat = game.ViewFor(0).CurrentPlayer;
        View = game.ViewFor(Seat);
    }

    private Task SendState(string? error = null) => IsLocal || game is null
        ? Task.CompletedTask
        : Send(new NetworkMessage { Type = "state", GameId = gameId, View = game.ViewFor(1), Error = error });

    private async Task Send(NetworkMessage message)
    {
        try { await (await Module()).InvokeVoidAsync("send", JsonSerializer.Serialize(message, WireJsonContext.Default.NetworkMessage)); }
        catch (JSException ex) { await OnNetworkError(CleanError(ex)); }
    }

    public async Task CopyInvite() => await Copy(navigation.BaseUri + "?room=" + Uri.EscapeDataString(RoomCode), "Invite link copied.");
    public async Task CopyCode() => await Copy(RoomCode, "Room code copied.");
    private async Task Copy(string text, string success)
    {
        try { await (await Module()).InvokeVoidAsync("copy", text); Status = success; Error = null; }
        catch (JSException ex) { Error = CleanError(ex); }
        Changed?.Invoke();
    }

    public async Task Leave() => await ResetSession();

    private async Task<int> ResetSession()
    {
        var generation = ++sessionGeneration;
        commandTimeout?.Cancel();
        View = null;
        game = null;
        RoomCode = "";
        Connected = Busy = IsLocal = IsHost = localRematch = remoteRematch = false;
        Seat = 0;
        Error = null;
        Status = "Create or join a game.";
        Changed?.Invoke();
        if (module is not null) await module.InvokeVoidAsync("close");
        return generation;
    }

    private static string CleanError(Exception ex) => ex.Message.Split('\n')[0];

    public async ValueTask DisposeAsync()
    {
        await Leave();
        commandTimeout?.Dispose();
        reference?.Dispose();
        if (module is not null) await module.DisposeAsync();
    }

    private sealed class NetworkMessage
    {
        public int Version { get; set; } = 1;
        public string Type { get; set; } = "";
        public string GameId { get; set; } = "";
        public int Revision { get; set; }
        public GameAction? Action { get; set; }
        public GameView? View { get; set; }
        public string? Error { get; set; }
    }

    // Source-generated metadata keeps the wire protocol usable after WASM trimming.
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true, UseStringEnumConverter = true, MaxDepth = 32)]
    [JsonSerializable(typeof(NetworkMessage))]
    private partial class WireJsonContext : JsonSerializerContext;
}

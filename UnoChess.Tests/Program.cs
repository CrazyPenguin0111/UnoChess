using System.Text.Json;
using UnoChess.Core;
using static TestSupport;

var tests = new (string Name, Action Run)[]
{
    ("New games deal five cards and a standard chess position", () =>
    {
        var game = new UnoGame(1234);
        var white = game.ViewFor(0);
        Equal(5, white.Hand.Count);
        Equal(5, game.ViewFor(1).Hand.Count);
        Equal(32, white.Board.Count(piece => piece is not null));
        Equal(0, white.CurrentPlayer);
        Equal("card", white.Phase);
        Equal(CardKind.Number, white.TopCard.Kind);
        Equal(PieceColor.White, white.PlayerColors[0]);
    }),
    ("The deck has 108 cards, the standard distribution, and unique IDs", () =>
    {
        var deck = UnoGame.CreateDeck();
        Equal(108, deck.Count);
        Equal(108, deck.Select(card => card.Id).Distinct().Count());
        foreach (var color in new[] { CardColor.Red, CardColor.Yellow, CardColor.Green, CardColor.Blue })
        {
            Equal(25, deck.Count(card => card.Color == color));
            Equal(1, deck.Count(card => card.Color == color && card.Kind == CardKind.Number && card.Number == 0));
            for (var number = 1; number <= 9; number++)
                Equal(2, deck.Count(card => card.Color == color && card.Kind == CardKind.Number && card.Number == number));
            foreach (var kind in new[] { CardKind.Reverse, CardKind.Skip, CardKind.DrawTwo })
                Equal(2, deck.Count(card => card.Color == color && card.Kind == kind));
        }
        Equal(4, deck.Count(card => card.Kind == CardKind.Wild));
        Equal(4, deck.Count(card => card.Kind == CardKind.WildDrawFour));
    }),
    ("Initial chess moves respect blockers and pawn movement", () =>
    {
        var board = ChessPosition.FromFen(ChessPosition.InitialFen);
        Equal(20, board.LegalMoves(PieceColor.White).Count);
        HasMove(board, PieceColor.White, "e2", "e4");
        HasMove(board, PieceColor.White, "b1", "c3");
        NoMove(board, PieceColor.White, "c1", "h6");
        NoMove(board, PieceColor.White, "a1", "a3");
        NoMove(board, PieceColor.White, "e2", "f3");
    }),
    ("Pinned pieces cannot expose their king", () =>
    {
        var board = ChessPosition.FromFen("k3r3/8/8/8/8/8/4R3/4K3 w - - 0 1");
        NoMove(board, PieceColor.White, "e2", "d2");
        HasMove(board, PieceColor.White, "e2", "e8");
    }),
    ("Alternating initial-position move trees match chess perft counts", () =>
    {
        var board = ChessPosition.FromFen(ChessPosition.InitialFen);
        Equal(400L, Perft(board, PieceColor.White, 2));
        Equal(8902L, Perft(board, PieceColor.White, 3));
    }),
    ("A checked king must move to a safe square", () =>
    {
        var board = ChessPosition.FromFen("k3r3/8/8/8/8/8/8/4K3 w - - 0 1");
        True(board.InCheck(PieceColor.White));
        HasMove(board, PieceColor.White, "e1", "d1");
        NoMove(board, PieceColor.White, "e1", "e2");
    }),
    ("Checkmate and stalemate are distinct positions", () =>
    {
        var mate = ChessPosition.FromFen("7k/6Q1/5K2/8/8/8/8/8 b - - 0 1");
        True(mate.InCheck(PieceColor.Black));
        Equal(0, mate.LegalMoves(PieceColor.Black).Count);
        var stale = ChessPosition.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1");
        False(stale.InCheck(PieceColor.Black));
        Equal(0, stale.LegalMoves(PieceColor.Black).Count);
    }),
    ("Castling cannot cross an attacked square", () =>
    {
        var board = ChessPosition.FromFen("k4r2/8/8/8/8/8/8/4K2R w K - 0 1");
        NoMove(board, PieceColor.White, "e1", "g1");
    }),
    ("Legal castling moves both king and rook", () =>
    {
        var kingSide = ChessPosition.FromFen("k7/8/8/8/8/8/8/4K2R w K - 0 1");
        HasMove(kingSide, PieceColor.White, "e1", "g1");
        kingSide.Apply(Move("e1", "g1"));
        Equal(PieceKind.King, kingSide.Board[Square("g1")]!.Kind);
        Equal(PieceKind.Rook, kingSide.Board[Square("f1")]!.Kind);
        True(kingSide.Board[Square("h1")] is null);
        var queenSide = ChessPosition.FromFen("7k/8/8/8/8/8/8/R3K3 w Q - 0 1");
        HasMove(queenSide, PieceColor.White, "e1", "c1");
        queenSide.Apply(Move("e1", "c1"));
        Equal(PieceKind.King, queenSide.Board[Square("c1")]!.Kind);
        Equal(PieceKind.Rook, queenSide.Board[Square("d1")]!.Kind);
    }),
    ("A rook that moves and returns loses castling rights", () =>
    {
        var board = ChessPosition.FromFen("k7/8/8/8/8/8/8/4K2R w K - 0 1");
        board.Apply(Move("h1", "h2"));
        board.Apply(Move("h2", "h1"));
        NoMove(board, PieceColor.White, "e1", "g1");
    }),
    ("En passant removes the pawn and expires after the next chess move", () =>
    {
        var board = ChessPosition.FromFen("7k/3p4/8/4P3/8/8/8/K7 b - - 0 1");
        board.Apply(Move("d7", "d5"));
        HasMove(board, PieceColor.White, "e5", "d6");
        board.Apply(Move("e5", "d6"));
        True(board.Board[Square("d5")] is null);
        Equal(PieceKind.Pawn, board.Board[Square("d6")]!.Kind);
        var expired = ChessPosition.FromFen("7k/3p4/8/4P3/8/8/8/K7 b - - 0 1");
        expired.Apply(Move("d7", "d5"));
        expired.Apply(Move("h8", "g8"));
        NoMove(expired, PieceColor.White, "e5", "d6");
    }),
    ("En passant cannot expose your king", () =>
    {
        var board = ChessPosition.FromFen("k3r3/8/8/3pP3/8/8/8/4K3 w - d6 0 1");
        NoMove(board, PieceColor.White, "e5", "d6");
    }),
    ("Promotion offers all four pieces and applies the selected piece", () =>
    {
        var board = ChessPosition.FromFen("7k/P7/8/8/8/8/8/7K w - - 0 1");
        var promotions = board.LegalMoves(PieceColor.White).Where(move => move.From == Square("a7") && move.To == Square("a8")).ToList();
        Equal(4, promotions.Count);
        True(promotions.Select(move => move.Promotion).ToHashSet().SetEquals([PieceKind.Queen, PieceKind.Rook, PieceKind.Bishop, PieceKind.Knight]));
        board.Apply(Move("a7", "a8", PieceKind.Knight));
        Equal(PieceKind.Knight, board.Board[Square("a8")]!.Kind);
    }),
    ("Kings cannot be captured or moved next to each other", () =>
    {
        var board = ChessPosition.FromFen("4k3/8/8/8/8/8/4R3/4K3 w - - 0 1");
        NoMove(board, PieceColor.White, "e2", "e8");
        var kings = ChessPosition.FromFen("8/8/8/8/8/4k3/8/4K3 w - - 0 1");
        NoMove(kings, PieceColor.White, "e1", "e2");
    }),
    ("Number cards match either number or color", () =>
    {
        var byNumber = Card(CardColor.Yellow, 5);
        var game = Game([byNumber, Card(CardColor.Blue, 8)]);
        Accepted(game, 0, Play(byNumber));
        Equal(5, game.ViewFor(0).MovesRemaining);
        Equal(CardColor.Yellow, game.ViewFor(0).ActiveColor);
        var byColor = Card(CardColor.Red, 8);
        var other = Game([byColor, Card(CardColor.Blue, 1)]);
        Accepted(other, 0, Play(byColor));
        Equal(8, other.ViewFor(0).MovesRemaining);
    }),
    ("Action symbols match across colors", () =>
    {
        var skip = Card(CardColor.Blue, CardKind.Skip);
        var game = Game([skip, Card(CardColor.Blue, 1)], top: Card(CardColor.Green, CardKind.Skip), activeColor: CardColor.Green);
        Accepted(game, 0, Play(skip));
        Equal(CardColor.Blue, game.ViewFor(0).ActiveColor);
        Equal(1, game.ViewFor(0).MovesRemaining);
    }),
    ("Wild chooses an active color and permits one move", () =>
    {
        var wild = Card(CardColor.Wild, CardKind.Wild);
        var game = Game([wild, Card(CardColor.Blue, 1)]);
        Accepted(game, 0, Play(wild, CardColor.Green));
        Equal(CardColor.Green, game.ViewFor(0).ActiveColor);
        Equal(1, game.ViewFor(0).MovesRemaining);
    }),
    ("Number cards grant consecutive moves, including the same piece", () =>
    {
        var three = Card(CardColor.Red, 3);
        var game = Game([three, Card(CardColor.Blue, 1)]);
        Accepted(game, 0, Play(three));
        Accepted(game, 0, MoveAction("e2", "e3"));
        Equal(2, game.ViewFor(0).MovesRemaining);
        Accepted(game, 0, MoveAction("e3", "e4"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Accepted(game, 0, MoveAction("e4", "e5"));
        Equal(1, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        Equal(0, game.ViewFor(0).MovesRemaining);
    }),
    ("Zero grants no moves and passes even while checked", () =>
    {
        var zero = Card(CardColor.Red, 0);
        var game = Game([zero, Card(CardColor.Blue, 1)], fen: "k3r3/8/8/8/8/8/8/4K3 w - - 0 1");
        Accepted(game, 0, Play(zero));
        Equal(1, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        Equal(0, game.ViewFor(0).MovesRemaining);
    }),
    ("A checking number card keeps every move exclusive to its player before the opponent's fresh budget", () =>
    {
        var three = Card(CardColor.Red, 3);
        var two = Card(CardColor.Red, 2);
        var hostBackup = Card(CardColor.Blue, 1);
        var game = Game([three, hostBackup], fen: "7k/8/8/8/8/8/R7/K7 w - - 0 1",
            opponentHand: [two, Card(CardColor.Green, 1)]);
        Accepted(game, 0, Play(three));
        Accepted(game, 0, MoveAction("a2", "h2"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("move", game.ViewFor(0).Phase);
        Equal(2, game.ViewFor(0).MovesRemaining);
        Equal(2, game.ViewFor(1).MovesRemaining);
        True(game.ViewFor(0).LegalMoves.Count > 0);
        Equal(0, game.ViewFor(1).LegalMoves.Count);
        RejectedWithoutMutation(game, 1, Play(two));
        RejectedWithoutMutation(game, 1, new GameAction { Kind = "draw" });
        RejectedWithoutMutation(game, 1, MoveAction("h8", "g8"));
        RejectedWithoutMutation(game, 0, MoveAction("h8", "g8"));
        Accepted(game, 0, MoveAction("h2", "h3"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal(1, game.ViewFor(0).MovesRemaining);
        RejectedWithoutMutation(game, 1, MoveAction("h8", "g8"));
        Accepted(game, 0, MoveAction("h3", "h4"));
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
        Equal(0, game.ViewFor(1).MovesRemaining);
        True(game.ViewFor(1).InCheck);
        RejectedWithoutMutation(game, 1, MoveAction("h8", "g8"));
        Accepted(game, 1, Play(two));
        Equal(2, game.ViewFor(1).MovesRemaining);
        Equal(0, game.ViewFor(0).LegalMoves.Count);
        RejectedWithoutMutation(game, 0, Play(hostBackup));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "draw" });
        RejectedWithoutMutation(game, 0, MoveAction("h4", "h5"));
        Accepted(game, 1, MoveAction("h8", "g8"));
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal(1, game.ViewFor(1).MovesRemaining);
        RejectedWithoutMutation(game, 0, MoveAction("h4", "h5"));
        Accepted(game, 1, MoveAction("g8", "f8"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        Equal(0, game.ViewFor(0).MovesRemaining);
    }),
    ("Checkmate wins on the first of five moves without handing the turn to the opponent", () =>
    {
        var game = GameInMovePhase("7k/5Q2/5K2/8/8/8/8/8 w - - 0 1", moves: 5, skip: true);
        Accepted(game, 0, MoveAction("f7", "g7"));
        Equal<int?>(0, game.ViewFor(0).Winner);
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal(0, game.ViewFor(0).MovesRemaining);
        Equal("finished", game.ViewFor(0).Phase);
        True(game.ViewFor(0).Result?.Contains("checkmate", StringComparison.OrdinalIgnoreCase) == true);
        RejectedWithoutMutation(game, 1, new GameAction { Kind = "draw" });
    }),
    ("Stalemate ends the game as a draw", () =>
    {
        var game = GameInMovePhase("7k/4Q3/6K1/8/8/8/8/8 w - - 0 1", moves: 1);
        Accepted(game, 0, MoveAction("e7", "f7"));
        var view = game.ViewFor(0);
        True(view.Winner is null);
        True(view.Result?.Contains("stalemate", StringComparison.OrdinalIgnoreCase) == true);
        RejectedWithoutMutation(game, 1, new GameAction { Kind = "draw" });
    }),
    ("Reverse swaps army ownership and permits movement with the new army", () =>
    {
        var reverse = Card(CardColor.Red, CardKind.Reverse);
        var game = Game([reverse, Card(CardColor.Blue, 1)]);
        var beforeBoard = JsonSerializer.Serialize(game.ViewFor(0).Board);
        Accepted(game, 0, Play(reverse));
        var view = game.ViewFor(0);
        Equal(PieceColor.Black, view.PlayerColors[0]);
        Equal(PieceColor.White, view.PlayerColors[1]);
        Equal(beforeBoard, JsonSerializer.Serialize(view.Board));
        Accepted(game, 0, MoveAction("e7", "e6"));
        Equal(1, game.ViewFor(0).CurrentPlayer);
    }),
    ("Reverse retains its move even when swapping a checked army to the opponent", () =>
    {
        var reverse = Card(CardColor.Red, CardKind.Reverse);
        var game = Game([reverse, Card(CardColor.Blue, 1)], fen: "k3r3/8/8/8/8/8/8/4K3 w - - 0 1");
        Accepted(game, 0, Play(reverse));
        var view = game.ViewFor(1);
        Equal(0, view.CurrentPlayer);
        Equal(PieceColor.White, view.PlayerColors[1]);
        Equal(PieceColor.Black, view.PlayerColors[0]);
        Equal("move", view.Phase);
        Equal(1, view.MovesRemaining);
        Equal(0, view.LegalMoves.Count);
        RejectedWithoutMutation(game, 1, MoveAction("e1", "d1"));
        Accepted(game, 0, MoveAction("e8", "e7"));
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
        True(game.ViewFor(1).InCheck);
    }),
    ("Skip gives the same player the next card turn", () =>
    {
        var skip = Card(CardColor.Red, CardKind.Skip);
        var game = Game([skip, Card(CardColor.Blue, 1)]);
        Accepted(game, 0, Play(skip));
        Accepted(game, 0, MoveAction("e2", "e3"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
    }),
    ("Giving nonmate check does not cancel Skip", () =>
    {
        var skip = Card(CardColor.Red, CardKind.Skip);
        var next = Card(CardColor.Red, 2);
        var game = Game([skip, next, Card(CardColor.Blue, 1)], fen: "7k/8/8/8/8/8/R7/K7 w - - 0 1");
        Accepted(game, 0, Play(skip));
        Accepted(game, 0, MoveAction("a2", "h2"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        Equal(0, game.ViewFor(0).MovesRemaining);
        RejectedWithoutMutation(game, 1, MoveAction("h8", "g8"));
        RejectedWithoutMutation(game, 1, new GameAction { Kind = "draw" });
        Accepted(game, 0, Play(next));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal(2, game.ViewFor(0).MovesRemaining);
    }),
    ("Draw Two waits for a response and accepting it does not skip the opponent", () =>
    {
        var draw = Card(CardColor.Red, CardKind.DrawTwo);
        var response = Card(CardColor.Red, 3);
        var game = Game([draw, Card(CardColor.Blue, 1)],
            opponentHand: [response, Card(CardColor.Yellow, 8)],
            drawPile: [Card(CardColor.Green, 7), Card(CardColor.Yellow, 8)]);
        Accepted(game, 0, Play(draw));
        Equal(2, game.ViewFor(1).Hand.Count);
        Equal(2, game.ViewFor(0).PendingDrawCount);
        Equal(2, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(0).MovesRemaining);
        RejectedWithoutMutation(game, 1, new GameAction { Kind = "draw" });
        Accepted(game, 0, MoveAction("e2", "e3"));
        Equal(1, game.ViewFor(0).CurrentPlayer);
        Accepted(game, 1, new GameAction { Kind = "draw" });
        Equal(4, game.ViewFor(1).Hand.Count);
        Equal(0, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
        Accepted(game, 1, Play(response));
        Equal(3, game.ViewFor(1).MovesRemaining);
        Accepted(game, 1, MoveAction("e7", "e6"));
        Equal(2, game.ViewFor(1).MovesRemaining);
    }),
    ("Wild Draw Four leaves a four-card penalty and sets the chosen color", () =>
    {
        var draw = Card(CardColor.Wild, CardKind.WildDrawFour);
        var game = Game([draw, Card(CardColor.Blue, 1)], drawPile: [Card(CardColor.Green, 1), Card(CardColor.Green, 2), Card(CardColor.Green, 3), Card(CardColor.Green, 4)]);
        Accepted(game, 0, Play(draw, CardColor.Yellow));
        Equal(2, game.ViewFor(1).Hand.Count);
        Equal(4, game.ViewFor(1).PendingDrawCount);
        Equal(CardColor.Yellow, game.ViewFor(0).ActiveColor);
        Equal(1, game.ViewFor(0).MovesRemaining);
        Accepted(game, 0, MoveAction("e2", "e3"));
        Accepted(game, 1, new GameAction { Kind = "draw" });
        Equal(6, game.ViewFor(1).Hand.Count);
        Equal(0, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
    }),
    ("Mixed draw cards stack across turns and accepting the total starts a fresh penalty", () =>
    {
        var redTwo = Card(CardColor.Red, CardKind.DrawTwo);
        var blueTwo = Card(CardColor.Blue, CardKind.DrawTwo);
        var greenTwo = Card(CardColor.Green, CardKind.DrawTwo);
        var yellowTwo = Card(CardColor.Yellow, CardKind.DrawTwo);
        var firstFour = Card(CardColor.Wild, CardKind.WildDrawFour);
        var secondFour = Card(CardColor.Wild, CardKind.WildDrawFour);
        var drawable = Enumerable.Range(0, 20).Select(i => Card(CardColor.Green, i % 10)).ToList();
        var game = Game([redTwo, firstFour, secondFour, Card(CardColor.Blue, 1)],
            opponentHand: [blueTwo, greenTwo, yellowTwo], drawPile: drawable);
        Accepted(game, 0, Play(redTwo));
        Equal(2, game.ViewFor(0).PendingDrawCount);
        Accepted(game, 0, MoveAction("e2", "e3"));
        Accepted(game, 1, Play(blueTwo));
        Equal(4, game.ViewFor(0).PendingDrawCount);
        Equal(CardColor.Blue, game.ViewFor(0).ActiveColor);
        Accepted(game, 1, MoveAction("e7", "e6"));
        Accepted(game, 0, Play(firstFour, CardColor.Green));
        Equal(8, game.ViewFor(0).PendingDrawCount);
        Accepted(game, 0, MoveAction("e3", "e4"));
        Accepted(game, 1, Play(greenTwo));
        Equal(10, game.ViewFor(0).PendingDrawCount);
        Accepted(game, 1, MoveAction("e6", "e5"));
        Accepted(game, 0, Play(secondFour, CardColor.Yellow));
        Equal(14, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(0).Hand.Count);
        Equal(1, game.ViewFor(1).Hand.Count);
        Accepted(game, 0, MoveAction("g1", "f3"));
        var beforeBoard = JsonSerializer.Serialize(game.ViewFor(1).Board);
        Accepted(game, 1, new GameAction { Kind = "draw" });
        Equal(15, game.ViewFor(1).Hand.Count);
        Equal(0, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
        Equal(beforeBoard, JsonSerializer.Serialize(game.ViewFor(1).Board));
        True(game.ViewFor(1).Hand.Select(c => c.Id).ToHashSet().SetEquals(drawable.Take(14).Select(c => c.Id).Append(yellowTwo.Id)));
        False(game.ViewFor(1).Hand.Any(c => c.Id == drawable[14].Id));
        Accepted(game, 1, Play(yellowTwo));
        Equal(2, game.ViewFor(0).PendingDrawCount);
        Equal(1, game.ViewFor(1).MovesRemaining);
    }),
    ("A player may accept a penalty even when holding a matching draw card", () =>
    {
        var stackable = Card(CardColor.Blue, CardKind.DrawTwo);
        var cards = Enumerable.Range(0, 7).Select(i => Card(CardColor.Red, i)).ToList();
        var game = Game([stackable, Card(CardColor.Red, 9)], drawPile: cards,
            top: Card(CardColor.Red, CardKind.DrawTwo), pendingDrawCount: 6);
        Accepted(game, 0, new GameAction { Kind = "draw" });
        Equal(8, game.ViewFor(0).Hand.Count);
        Equal(0, game.ViewFor(0).PendingDrawCount);
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        True(game.ViewFor(0).Hand.Any(c => c.Id == stackable.Id));
        False(game.ViewFor(0).Hand.Any(c => c.Id == cards[6].Id));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "draw" });
    }),
    ("Pending penalties reject ordinary cards and wrong-color Draw Two without mutation", () =>
    {
        var blocked = new[]
        {
            Card(CardColor.Red, 5), Card(CardColor.Red, CardKind.Skip),
            Card(CardColor.Red, CardKind.Reverse), Card(CardColor.Wild, CardKind.Wild),
            Card(CardColor.Blue, CardKind.DrawTwo)
        };
        var matching = Card(CardColor.Red, CardKind.DrawTwo);
        var game = Game([.. blocked, matching], top: Card(CardColor.Wild, CardKind.WildDrawFour), pendingDrawCount: 4);
        foreach (var card in blocked) RejectedWithoutMutation(game, 0, Play(card));
        RejectedWithoutMutation(game, 0, MoveAction("e2", "e4"));
        Accepted(game, 0, Play(matching));
        Equal(6, game.ViewFor(1).PendingDrawCount);
        Equal(1, game.ViewFor(0).MovesRemaining);
    }),
    ("Wild Draw Four stacks on another Wild Draw Four regardless of chosen color", () =>
    {
        var four = Card(CardColor.Wild, CardKind.WildDrawFour);
        var game = Game([four, Card(CardColor.Blue, 1)], top: Card(CardColor.Wild, CardKind.WildDrawFour),
            activeColor: CardColor.Green, pendingDrawCount: 4);
        RejectedWithoutMutation(game, 0, Play(four, CardColor.Wild));
        Accepted(game, 0, Play(four, CardColor.Yellow));
        Equal(8, game.ViewFor(0).PendingDrawCount);
        Equal(CardColor.Yellow, game.ViewFor(0).ActiveColor);
        Equal(2, game.ViewFor(1).Hand.Count);
    }),
    ("Accepting a penalty recycles old discards but never draws the top card", () =>
    {
        var draw = Card(CardColor.Red, CardKind.DrawTwo);
        var oldTop = Card(CardColor.Red, 5);
        var available = Card(CardColor.Yellow, 7);
        var hostHand = new List<UnoCard> { draw, Card(CardColor.Blue, 1) };
        var guestHand = new List<UnoCard> { Card(CardColor.Green, 2), Card(CardColor.Yellow, 3) };
        var originalIds = hostHand.Concat(guestHand).Append(oldTop).Append(available).Select(c => c.Id).ToHashSet();
        var game = Game(hostHand, opponentHand: guestHand, drawPile: [available], top: oldTop);
        Accepted(game, 0, Play(draw));
        Accepted(game, 0, MoveAction("e2", "e3"));
        Accepted(game, 1, new GameAction { Kind = "draw" });
        Equal(0, game.ViewFor(1).PendingDrawCount);
        Equal(4, game.ViewFor(1).Hand.Count);
        True(game.ViewFor(1).Hand.Any(c => c.Id == available.Id));
        True(game.ViewFor(1).Hand.Any(c => c.Id == oldTop.Id));
        Equal(draw.Id, game.ViewFor(1).TopCard.Id);
        var allCards = game.ViewFor(0).Hand.Concat(game.ViewFor(1).Hand).Append(game.ViewFor(0).TopCard).ToList();
        Equal(originalIds.Count, allCards.Count);
        True(originalIds.SetEquals(allCards.Select(c => c.Id)));
    }),
    ("An exhausted finite deck settles only available penalty cards without skipping", () =>
    {
        foreach (var availableCount in new[] { 0, 1 })
        {
            var available = Enumerable.Range(0, availableCount).Select(_ => Card(CardColor.Green, 7)).ToList();
            var game = Game([Card(CardColor.Red, 3), Card(CardColor.Blue, 1)], drawPile: available,
                top: Card(CardColor.Red, CardKind.DrawTwo), pendingDrawCount: 6);
            var beforeBoard = JsonSerializer.Serialize(game.ViewFor(0).Board);
            Accepted(game, 0, new GameAction { Kind = "draw" });
            Equal(2 + availableCount, game.ViewFor(0).Hand.Count);
            Equal(0, game.ViewFor(0).PendingDrawCount);
            Equal(0, game.ViewFor(0).CurrentPlayer);
            Equal("card", game.ViewFor(0).Phase);
            Equal(beforeBoard, JsonSerializer.Serialize(game.ViewFor(0).Board));
        }
    }),
    ("A completed draw-card turn passes its check and penalty, and stacking requires a legal escape", () =>
    {
        var first = Card(CardColor.Red, CardKind.DrawTwo);
        var response = Card(CardColor.Blue, CardKind.DrawTwo);
        var game = Game([first, Card(CardColor.Blue, 1)], fen: "7k/8/8/8/8/8/R7/K7 w - - 0 1",
            opponentHand: [response, Card(CardColor.Red, 9)]);
        Accepted(game, 0, Play(first));
        Accepted(game, 0, MoveAction("a2", "h2"));
        Equal(1, game.ViewFor(1).CurrentPlayer);
        True(game.ViewFor(1).InCheck);
        Equal(2, game.ViewFor(1).PendingDrawCount);
        Accepted(game, 1, Play(response));
        Equal(4, game.ViewFor(1).PendingDrawCount);
        RejectedWithoutMutation(game, 1, MoveAction("h8", "h7"));
        Accepted(game, 1, MoveAction("h8", "g8"));
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal(4, game.ViewFor(0).PendingDrawCount);
    }),
    ("Only a valid final draw card may win while a penalty is pending", () =>
    {
        var plain = Card(CardColor.Red, 3);
        var blocked = Game([plain], top: Card(CardColor.Red, CardKind.DrawTwo), pendingDrawCount: 2);
        RejectedWithoutMutation(blocked, 0, Play(plain));
        foreach (var last in new[] { Card(CardColor.Blue, CardKind.DrawTwo), Card(CardColor.Wild, CardKind.WildDrawFour) })
        {
            var game = Game([last], top: Card(CardColor.Red, CardKind.DrawTwo), pendingDrawCount: 6);
            Accepted(game, 0, Play(last));
            Equal<int?>(0, game.ViewFor(0).Winner);
            Equal("finished", game.ViewFor(0).Phase);
            Equal(0, game.ViewFor(0).PendingDrawCount);
            Equal(0, game.ViewFor(0).MovesRemaining);
            Equal(2, game.ViewFor(1).Hand.Count);
        }
    }),
    ("Exhausting the available cards without a match passes safely", () =>
    {
        var drawn = Card(CardColor.Green, 7);
        var game = Game([Card(CardColor.Blue, 2), Card(CardColor.Green, 3)], drawPile: [drawn]);
        var previousTop = game.ViewFor(0).TopCard.Id;
        Accepted(game, 0, new GameAction { Kind = "draw" });
        Equal(3, game.ViewFor(0).Hand.Count);
        Equal(drawn.Id, game.ViewFor(0).Hand.Last().Id);
        Equal(1, game.ViewFor(0).CurrentPlayer);
        Equal(previousTop, game.ViewFor(0).TopCard.Id);
    }),
    ("Drawing continues to a match, retains every card, and grants normal moves", () =>
    {
        var first = Card(CardColor.Green, 7);
        var second = Card(CardColor.Yellow, 8);
        var match = Card(CardColor.Red, 3);
        var untouched = Card(CardColor.Blue, 6);
        var game = Game([Card(CardColor.Blue, 2), Card(CardColor.Green, 3)], drawPile: [first, second, match, untouched]);
        var beforeBoard = JsonSerializer.Serialize(game.ViewFor(0).Board);
        var previousTop = game.ViewFor(0).TopCard.Id;
        Accepted(game, 0, new GameAction { Kind = "draw" });
        Equal(0, game.ViewFor(0).CurrentPlayer);
        Equal("card", game.ViewFor(0).Phase);
        Equal(0, game.ViewFor(0).MovesRemaining);
        Equal(5, game.ViewFor(0).Hand.Count);
        foreach (var drawn in new[] { first, second, match })
            True(game.ViewFor(0).Hand.Any(card => card.Id == drawn.Id));
        False(game.ViewFor(0).Hand.Any(card => card.Id == untouched.Id));
        Equal(previousTop, game.ViewFor(0).TopCard.Id);
        Equal(beforeBoard, JsonSerializer.Serialize(game.ViewFor(0).Board));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "draw" });
        RejectedWithoutMutation(game, 0, MoveAction("e2", "e4"));
        Accepted(game, 0, Play(match));
        Equal(3, game.ViewFor(0).MovesRemaining);
        Equal("move", game.ViewFor(0).Phase);
        Accepted(game, 0, MoveAction("e2", "e4"));
        Equal(2, game.ViewFor(0).MovesRemaining);
        Equal(PieceKind.Pawn, game.ViewFor(0).Board[Square("e4")]!.Kind);
        Equal(0, game.ViewFor(0).CurrentPlayer);
    }),
    ("An exhausted draw pile recycles older discards, preserving the top", () =>
    {
        var zero = Card(CardColor.Red, 0);
        var previousTop = Card(CardColor.Red, 5);
        var game = Game([zero, Card(CardColor.Blue, 1)],
            opponentHand: [Card(CardColor.Green, 2), Card(CardColor.Yellow, 3)],
            drawPile: [], top: previousTop);
        Accepted(game, 0, Play(zero));
        Accepted(game, 1, new GameAction { Kind = "draw" });
        Equal(zero.Id, game.ViewFor(1).TopCard.Id);
        True(game.ViewFor(1).Hand.Any(card => card.Id == previousTop.Id));
        False(game.ViewFor(1).Hand.Any(card => card.Id == zero.Id));
        Equal(1, game.ViewFor(1).CurrentPlayer);
        Equal("card", game.ViewFor(1).Phase);
    }),
    ("Drawing across a reshuffle preserves all 108 unique cards", () =>
    {
        var deck = UnoGame.CreateDeck();
        var zero = deck.First(card => card.Color == CardColor.Red && card.Kind == CardKind.Number && card.Number == 0);
        var previousTop = deck.First(card => card.Color == CardColor.Red && card.Kind == CardKind.Number && card.Number == 5);
        var host = deck.Where(card => card.Id != previousTop.Id &&
            (card.Color == CardColor.Red || card.Kind is CardKind.Wild or CardKind.WildDrawFour ||
             (card.Kind == CardKind.Number && card.Number == 0))).ToList();
        var guest = new List<UnoCard>
        {
            deck.First(card => card.Color == CardColor.Green && card.Kind == CardKind.Number && card.Number == 2),
            deck.First(card => card.Color == CardColor.Yellow && card.Kind == CardKind.Number && card.Number == 3)
        };
        var assigned = host.Concat(guest).Append(previousTop).Select(card => card.Id).ToHashSet();
        var drawPile = deck.Where(card => !assigned.Contains(card.Id)).ToList();
        var game = Game(host, opponentHand: guest, drawPile: drawPile, top: previousTop);
        Accepted(game, 0, Play(zero));
        Accepted(game, 1, new GameAction { Kind = "draw" });
        var view = game.ViewFor(1);
        Equal(guest.Count + drawPile.Count + 1, view.Hand.Count);
        True(view.Hand.Any(card => card.Id == previousTop.Id));
        Equal(zero.Id, view.TopCard.Id);
        Equal(1, view.CurrentPlayer);
        Equal("card", view.Phase);
        var allCards = game.ViewFor(0).Hand.Concat(view.Hand).Append(view.TopCard).ToList();
        Equal(108, allCards.Count);
        Equal(108, allCards.Select(card => card.Id).Distinct().Count());
        True(allCards.Select(card => card.Id).ToHashSet().SetEquals(deck.Select(card => card.Id)));
    }),
    ("No drawable or recyclable cards passes without inventing a card", () =>
    {
        var game = Game([Card(CardColor.Blue, 2)], drawPile: []);
        Accepted(game, 0, new GameAction { Kind = "draw" });
        Equal(1, game.ViewFor(0).CurrentPlayer);
        Equal(1, game.ViewFor(0).Hand.Count);
    }),
    ("Playing the final card wins before chess moves or action effects", () =>
    {
        var last = Card(CardColor.Wild, CardKind.WildDrawFour);
        var game = Game([last], drawPile: [Card(CardColor.Green, 1), Card(CardColor.Green, 2), Card(CardColor.Green, 3), Card(CardColor.Green, 4)]);
        var beforeBoard = JsonSerializer.Serialize(game.ViewFor(0).Board);
        Accepted(game, 0, Play(last, CardColor.Blue));
        var view = game.ViewFor(0);
        Equal<int?>(0, view.Winner);
        Equal(0, view.Hand.Count);
        Equal(2, game.ViewFor(1).Hand.Count);
        Equal(0, view.MovesRemaining);
        Equal(beforeBoard, JsonSerializer.Serialize(view.Board));
        RejectedWithoutMutation(game, 0, MoveAction("e2", "e4"));
    }),
    ("Invalid card, actor, phase, and color actions never mutate state", () =>
    {
        var mismatched = Card(CardColor.Blue, 2);
        var playable = Card(CardColor.Red, 3);
        var wild = Card(CardColor.Wild, CardKind.Wild);
        var game = Game([mismatched, playable, wild]);
        RejectedWithoutMutation(game, 0, Play(mismatched));
        RejectedWithoutMutation(game, 1, Play(playable));
        RejectedWithoutMutation(game, 2, Play(playable));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "play", CardId = -999 });
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "unknown" });
        RejectedWithoutMutation(game, 0, MoveAction("e2", "e4"));
        RejectedWithoutMutation(game, 0, Play(wild, CardColor.Wild));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "draw" });
        Accepted(game, 0, Play(playable));
        RejectedWithoutMutation(game, 0, Play(wild));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "draw" });
        RejectedWithoutMutation(game, 0, MoveAction("e2", "e5"));
        RejectedWithoutMutation(game, 0, MoveAction("e7", "e6"));
        RejectedWithoutMutation(game, 0, new GameAction { Kind = "move", From = -1, To = 64 });
    }),
    ("Guest views expose only the guest hand and public counts", () =>
    {
        var hostCard = Card(CardColor.Red, 9);
        hostCard.Id = 123456;
        var guestCard = Card(CardColor.Yellow, 8);
        var hiddenDeck = Card(CardColor.Green, 7);
        hiddenDeck.Id = 654321;
        var game = Game([hostCard], opponentHand: [guestCard], drawPile: [hiddenDeck]);
        var guest = game.ViewFor(1);
        Equal(guestCard.Id, guest.Hand.Single().Id);
        Equal(1, guest.HandCounts[0]);
        Equal(1, guest.HandCounts[1]);
        var json = JsonSerializer.Serialize(guest);
        False(json.Contains("123456", StringComparison.Ordinal));
        False(json.Contains("654321", StringComparison.Ordinal));
        False(typeof(GameView).GetProperties().Any(property => property.Name is "Hands" or "DrawPile"));
    }),
    ("Views are snapshots that cannot mutate the authoritative game", () =>
    {
        var game = new UnoGame(1234);
        var before = Snapshot(game);
        var view = game.ViewFor(0);
        view.Hand[0].Number = 123;
        view.Hand.Clear();
        view.HandCounts[0] = 123;
        view.PlayerColors[0] = PieceColor.Black;
        view.Board[0]!.Kind = PieceKind.King;
        view.TopCard.Id = -99;
        view.Log.Clear();
        Equal(before, Snapshot(game));
    }),
    ("Only the active player's move-phase view contains legal moves", () =>
    {
        var card = Card(CardColor.Red, 2);
        var game = Game([card, Card(CardColor.Blue, 1)]);
        Equal(0, game.ViewFor(0).LegalMoves.Count);
        Accepted(game, 0, Play(card));
        Equal(20, game.ViewFor(0).LegalMoves.Count);
        Equal(0, game.ViewFor(1).LegalMoves.Count);
    })
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try { run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failures++; Console.Error.WriteLine($"FAIL {name}\n  {error.Message}"); }
}
Console.WriteLine($"\n{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

internal static class TestSupport
{
    private static int nextCardId = 1;
    internal static void True(bool condition, string message = "Expected true.")
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    internal static void False(bool condition, string message = "Expected false.") => True(!condition, message);
    internal static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}.");
    }
    internal static int Square(string name) => (8 - (name[1] - '0')) * 8 + name[0] - 'a';
    internal static ChessMove Move(string from, string to, PieceKind promotion = PieceKind.Queen) =>
        new() { From = Square(from), To = Square(to), Promotion = promotion };
    internal static long Perft(ChessPosition position, PieceColor color, int depth)
    {
        if (depth == 0) return 1;
        long count = 0;
        foreach (var move in position.LegalMoves(color))
        {
            var next = position.Copy();
            next.Apply(move);
            count += Perft(next, ChessPosition.Opposite(color), depth - 1);
        }
        return count;
    }
    internal static GameAction MoveAction(string from, string to, PieceKind promotion = PieceKind.Queen) =>
        new() { Kind = "move", From = Square(from), To = Square(to), Promotion = promotion };
    internal static UnoCard Card(CardColor color, int number) =>
        new() { Id = nextCardId++, Color = color, Kind = CardKind.Number, Number = number };
    internal static UnoCard Card(CardColor color, CardKind kind) =>
        new() { Id = nextCardId++, Color = color, Kind = kind };
    internal static GameAction Play(UnoCard card, CardColor chosenColor = CardColor.Red) =>
        new() { Kind = "play", CardId = card.Id, ChosenColor = chosenColor };
    internal static UnoGame Game(List<UnoCard> hand, string? fen = null, List<UnoCard>? opponentHand = null,
        List<UnoCard>? drawPile = null, UnoCard? top = null, CardColor activeColor = CardColor.Red, int pendingDrawCount = 0) =>
        UnoGame.CreateForTesting(new GameFixture
        {
            Fen = fen ?? ChessPosition.InitialFen,
            Hands = [hand, opponentHand ?? [Card(CardColor.Green, 2), Card(CardColor.Yellow, 3)]],
            DrawPile = drawPile ?? [Card(CardColor.Blue, 6), Card(CardColor.Yellow, 7)],
            TopCard = top ?? new UnoCard { Id = 1000, Color = CardColor.Red, Kind = CardKind.Number, Number = 5 },
            ActiveColor = activeColor,
            PendingDrawCount = pendingDrawCount
        });
    internal static UnoGame GameInMovePhase(string fen, int moves, bool skip = false) =>
        UnoGame.CreateForTesting(new GameFixture
        {
            Fen = fen,
            Hands = [[Card(CardColor.Red, 3), Card(CardColor.Blue, 4)], [Card(CardColor.Green, 2), Card(CardColor.Yellow, 3)]],
            MovesRemaining = moves,
            Phase = "move",
            SkipOpponent = skip
        });
    internal static void HasMove(ChessPosition board, PieceColor color, string from, string to) =>
        True(board.LegalMoves(color).Any(move => move.From == Square(from) && move.To == Square(to)), $"Expected legal move {from}–{to}.");
    internal static void NoMove(ChessPosition board, PieceColor color, string from, string to) =>
        False(board.LegalMoves(color).Any(move => move.From == Square(from) && move.To == Square(to)), $"Unexpected legal move {from}–{to}.");
    internal static void Accepted(UnoGame game, int player, GameAction action)
    {
        var result = game.Apply(player, action);
        True(result.Success, result.Error ?? "Expected the action to succeed.");
    }
    internal static string Snapshot(UnoGame game) => JsonSerializer.Serialize(new[] { game.ViewFor(0), game.ViewFor(1) });
    internal static void RejectedWithoutMutation(UnoGame game, int player, GameAction action)
    {
        var before = Snapshot(game);
        var result = game.Apply(player, action);
        False(result.Success, "Expected the action to be rejected.");
        True(!string.IsNullOrWhiteSpace(result.Error), "A rejected action must explain why it failed.");
        Equal(before, Snapshot(game));
    }
}

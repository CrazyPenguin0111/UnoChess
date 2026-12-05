# Uno Chess

A two-player chess variant written in C# and Blazor WebAssembly. Play an UNO-style card to decide how many chess moves you get, switch armies with Reverse, and win by capturing every opposing piece or by playing your final card.

**[Play Uno Chess](https://CrazyPenguin0111.github.io/UnoChess/)** · [Source](https://github.com/CrazyPenguin0111/UnoChess)

## Play with a friend

1. Open the site and create a room.
2. Share the invite link or eight-character room code with your friend.
3. The invite link joins automatically. With a code, your friend opens the site, enters the code, and joins.
4. Keep both browser tabs open for the entire game. Colors are randomly assigned, and White starts.

No account, download, or payment is required. A room holds exactly two players. Cards and game state are kept in memory; refreshing or closing the room creator's tab ends that room. Room codes are invitations, so share yours with the person you want to play.

Drag a playable card onto the discard pile, or select it and press **Play card**. The played card is shared before its chess moves. Wild cards open the color picker. On touch screens, drag upward to play or swipe horizontally to browse your hand. The logo returns to the lobby and leaves the current room. The **Rules** link opens the complete reference without leaving the game.

## Rules

Each player starts with **five cards** from the classic finite **108-card deck**: 76 number cards, 24 colored action cards, four Wilds, and four Wild Draw Fours. This matches [Mattel's classic deck](https://service.mattel.com/instruction_sheets/B0001-Eng.pdf); bonus cards from newer 112-card editions are not included. The board starts in the standard chess position. White and Black are **randomly assigned for every game and rematch**, and White moves first. A numbered card starts the discard pile.

On your turn, play a card matching the discard pile's active color, number, or action symbol. Wild cards can be played on any color and let you choose the next active color. After playing a card, make all the permitted legal chess moves with your current army while your opponent waits. The move allowance belongs only to the player who played the card; the next player must play their own card to receive their own moves. You may move the same piece more than once.

| Card | Effect | Chess moves |
| --- | --- | --- |
| Number 0–9 | Set the active color and number | Exactly the printed number |
| Skip | Skip your opponent's next card turn | 1 |
| Reverse | Rotate your view 180° and exchange control of the white and black armies | 1 with your new army |
| Draw 2 | Add two cards to the pending draw penalty | 1 |
| Wild | Choose the active color | 1 |
| Wild Draw 4 | Choose the active color and add four cards to the pending draw penalty | 1 |

On a normal turn, if you cannot play a card, draw until you get a playable card. You keep every card drawn. Play the matching card, then take its normal number of chess moves. You cannot draw while holding a playable card.

**Draw cards stack.** After a Draw 2 or Wild Draw 4, the next player must stack a matching draw card or accept the accumulated penalty. Each stacked card adds to the total and still gives its player one chess move before the other player responds. A Draw 2 can stack on any Draw 2; a Wild Draw 4 can stack on either draw card; a Draw 2 can stack on a Wild Draw 4 only when it matches the chosen active color. Numbers, regular Wilds, Skip, and Reverse cannot be played while a penalty is pending.

Accepting the penalty draws the total, or as many cards as the finite deck can supply, and clears it. The player then keeps their normal card turn: play a matching card and take its moves, or draw until playable if needed. Accepting does not skip a turn. There is no challenge rule.

When the draw pile runs out, previously played cards are shuffled back into it, keeping the top discard in place. No new cards are created. Drawing continues across this reshuffle until a match is found. If all available cards are exhausted without a match and there are no older discards to recycle, your turn passes.

You win **immediately when you play your last card**, before its chess moves or action effect, or when you **capture every piece in the opponent's current army, including all pawns**. Capturing only the king does not win.

**Stalemate is a draw with neither player winning.** It occurs when the active player's remaining army has no legal chess moves. This is checked when their turn begins, before playing or drawing cards, during their move sequence, and after Reverse changes their army. The other army's mobility is checked only when its turn arrives; Skip still skips that turn.

### Chess and variant details

- Pieces keep their standard movement, including en passant and promotion. Kings move one square and can be captured like other pieces. There is no check, checkmate, or king-safety restriction.
- Castling requires an unmoved king and rook in their starting positions with an empty path. Attacked squares do not prevent it.
- Reverse exchanges players' armies, not the physical locations or movement directions of the pieces. You take the card's move with your new army.
- A 0 card gives zero moves and ends the turn. Exhausting all drawable cards without a match also passes.
- En passant is available only on the immediately following chess move, even when one player has several moves in a row. Card actions alone do not consume it.
- Action cards match an identical symbol across colors. Wild Draw 4 is always playable. There is no requirement to call “UNO.”
- There are no repetition, fifty-move, or insufficient-material draws, and no scoring rounds. You can leave and start another room by agreement.

## Run locally

Install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), then run:

```sh
git clone https://github.com/CrazyPenguin0111/UnoChess.git
cd UnoChess
dotnet run --project UnoChess.Web
```

Open the local URL printed by .NET. To test a room on one computer, open two browser tabs and create a room in one, then join it in the other. Both tabs need internet access for peer discovery even when the site is served locally.

Run the C# rule and multiplayer session tests:

```sh
dotnet run --project UnoChess.Tests -c Release
dotnet run --project UnoChess.SessionTests -c Release
```

With Node.js 20 or later installed, run the JavaScript transport and interaction tests:

```sh
node scripts/rooms.test.mjs
node scripts/cards.test.mjs
```

These suites have no test-framework dependencies. They cover chess and card rules, hidden-hand views, session messages, connection lifecycle, and room transport behavior using local fakes. The transport suite also exercises serialization in the actual bundled PeerJS library. The automated tests do not require a live signaling service or browser.

Build a static release:

```sh
dotnet publish UnoChess.Web -c Release -o publish -p:WasmBuildNative=false
```

The files to host are in `publish/wwwroot`. Serve that directory with a static HTTP server; opening `index.html` directly with `file://` will not work.

## GitHub Pages deployment

The repository includes [a deployment workflow](.github/workflows/deploy.yml) that runs all four test suites, publishes the Blazor WebAssembly app, adjusts its base URL for the repository, versions the stylesheet by its contents, adds a `404.html` route fallback and `.nojekyll`, and deploys the static files.

In **Settings → Pages → Build and deployment**, set **Source** to **GitHub Actions**. Push to `main`, or run **Build, test, and deploy Uno Chess** from the Actions tab. Pull requests build and test without deploying. No hosting secrets or application server are required. This uses GitHub's [custom Pages workflow](https://docs.github.com/en/pages/getting-started-with-github-pages/using-custom-workflows-with-github-pages) support.

For a fork, the workflow derives the base path from the repository name. Update the play and source links above to match your account. User-site repositories named `<account>.github.io` use `/` as their base path.

## Multiplayer design and limitations

GitHub Pages serves static files, so the game uses **PeerJS signaling and a WebRTC data channel** instead of a C# game server. The C# rules engine runs in the browser through WebAssembly. The room creator's browser validates all game actions and sends the guest a view containing that guest's hand and only the host's card count. The guest never receives the host's hand or the draw pile.

The host is trusted: someone controlling the host browser can inspect the complete game state or modify their local program. This is designed for friendly games, not competitive play with an untrusted host. There is no database, account system, saved game, or reconnect recovery.

The default connection uses the public PeerJS signaling service. Service outages, ad blockers, school or corporate networks, and restrictive NAT/firewall setups can prevent rooms from connecting. Try another network if a room cannot connect. To deploy with your own signaling service or TURN relay, edit [`UnoChess.Web/wwwroot/js/config.js`](UnoChess.Web/wwwroot/js/config.js). A TURN relay may be needed when a direct peer connection is unavailable; credentials shipped in a static website are public, so use a provider intended for browser clients or short-lived credentials from a separate service.

## Project layout

- `UnoChess.Core` — C# chess rules, card rules, legal-move validation, and private/public game views.
- `UnoChess.Web` — Blazor user interface and the small JavaScript WebRTC transport.
- `UnoChess.Tests` — executable rule tests without a test framework dependency.
- `UnoChess.SessionTests` — C# tests for the multiplayer session and message protocol.
- `scripts/rooms.test.mjs` — JavaScript tests for the PeerJS connection lifecycle.
- `scripts/cards.test.mjs` — JavaScript tests for card dragging and the Reverse animation.
- `.github/workflows/deploy.yml` — test, publish, and GitHub Pages deployment.

The chess piece artwork is by [Cburnett](https://commons.wikimedia.org/wiki/User:Cburnett), used under the 3-clause BSD license. [Asset sources and license](UnoChess.Web/wwwroot/pieces/cburnett/README.md).

Uno Chess is an independent fan-made game and is not affiliated with the UNO brand or its owner.

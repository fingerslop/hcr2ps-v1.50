# hcr2ps

A private server for **Hill Climb Racing 2, version 1.50.2**.

You need a patched game client that connects to your server and accepts its certificate. 

## What works

- **Saves**: your progress is stored on the server
- **Cups**: all 59 of them, plus boss races. You race ghosts of real players close to your rank, and bots when there aren't enough
- **Adventure**: distance records and stars, counted right after the run
- **Seasons**: points for Legendary players
- **Teams**: create, search, join, kick, admins, the team chest and team chat
- **Leaderboards**: cups, adventure, single tracks and teams

New players only meet bots and other new players until they finish the tutorial and reach Bronze II.

## What doesn't

- Team events, public events, friends, challenges and divisions
- Shop promotions and real purchases
- Season names and season rewards. The game downloads those from Fingersoft, and that data isn't here

## Setup

1. Download the zip for your system from [Releases](../../releases) and unpack it.
2. Start `Hcr2Server`. It creates a `config.json`, a `data` folder and a `logs` folder.
3. Open these TCP ports in your firewall:

   | Port | Used for |
   | --- | --- |
   | 22995 | the game |
   | 3009 | promotions and purchase checks |
   | 31313 | team chat |

4. Point your client at the server and play.

**Optional: the original bots.** The first cup uses a few bot recordings that come with the game. Open the 1.50.2 APK as a zip and copy the `ghost_*.dat` files from `assets/Common/cups` to `data/cups`. Without them the server makes up simple ghosts.

## Config

Everything is in `config.json`. Restart the server after changing it.

| Setting | Default | |
| --- | --- | --- |
| `bindHost` | `0.0.0.0` | use `127.0.0.1` if only your own PC should reach it |
| `gamePort`, `httpPort`, `chatPort` | `22995`, `3009`, `31313` | |
| `dataDir`, `logDir` | `data`, `logs` | |
| `logPackets` | `false` | logs every message, for debugging |
| `season.enabled` | `true` | |
| `season.id` | `s55` | change it to start a new season |
| `season.durationDays` | `31` | |
| `season.endTimestamp` | `0` | unix time when the season ends for everyone. With `0` it runs from the day a player reaches Legendary |

To back up your server, stop it and copy the `data` folder.

## Good to know

There are no passwords. The game logs in with nothing but its player id, so anyone who knows an id can use that account. Run this for people you trust.

## Building it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet run
```

There are two branches, and GitHub builds every commit on them:

- `release` is the main branch, its builds show up as releases
- `dev` is for work in progress, its builds show up as prereleases

## How it works

The game sends protobuf messages over TLS, each with its length in front. There are no `.proto` files for it, so the server reads fields by number. The numbers were found by looking at the traffic and the game's code, and the comments say what they mean.

| Folder | |
| --- | --- |
| `src/Net` | connections, team chat (a tiny XMPP server) and the web server |
| `src/Protocol` | messages, and which request does what. Start with `RequestHandler.cs` |
| `src/Game` | the rules: saves, cups, ghosts, seasons, teams and leaderboards |

Some things that took a while to find out:

- The game matches replies by message number, so every request needs one, even an empty one.
- Saves have a version and the higher one wins. Sending a save back makes the game reload it, so the server only does that when it changed something.
- The game gets teams from field 47. It ignores field 46 in replies, even right after creating a team.
- Season points for cups come from the server, points for tasks come from the game. The server adds them up.
- The game saves after a win but not after 2nd to 4th place, so those points show up a bit later.

## Disclaimer

We are not affiliated with Fingersoft and contains no files from the game. Hill Climb Racing is a trademark of Fingersoft.

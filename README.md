# Strikers Chargedup Server

Your own online server for **Mario Strikers Charged Football** (Wii) with the mod [Strikers Chargedup](https://github.com/Nintold/strikers-chargedup). Wii and Dolphin play directly with each other, at home or over the internet, without Wiimmfi.

*Deutsche Anleitung: [weiter unten](#deutsch)*

![Tournament bracket with a running match on the web page](images/tournament.png)

Server and mod belong together: server 1.0.1 fits mod 1.0.0. Nothing of the game is in this repository.

## What it does

- **Lobbies** with a code of their own, places, balance, captain rule and number of matches, public or private
- **Rankings** for each lobby, in the game and on the web page
- **Tournaments** for up to 64 players, matches start by themselves, bracket with live goals on the web page
- **Web page** in English, German, French, Spanish and Italian, with admin and moderators, hall of fame, own pages and a log
- **Protection**: refuses cheat codes and changed versions of the mod, kick and ban by player, console or IP address

| On the web page | In the game |
| --- | --- |
| ![Overview of the lobbies](images/lobbies.png) | ![Choosing server and lobby](images/game-server.jpg) |
| All lobbies with their codes | Address and lobby code |
| ![Rules of a lobby](images/rules.png) | ![The same kind of bracket in the game](images/game-tournament.jpg) |
| Rules of a lobby, for the admin | Tournament bracket |

![Hall of fame](images/hall-of-fame.png)

## Which package?

Both are in the same [release](../../releases) and contain the same server.

| | Windows | Docker |
| --- | --- | --- |
| Best for | playing at home, or from your own PC | a rented server that is always on |
| Needs | Windows 10 or 11 (64 bit), nothing to install | Linux with Docker, amd64 or arm64 |
| Encrypted web page | no | yes, with your own domain |

### Windows

1. Unpack the ZIP file and start `Strikers-Chargedup-Server.exe`. Allow access for private networks.
2. The window shows the address of the PC and the admin password for the web page.
3. In the game, press the D-pad on "Select a Mii", choose your own server and enter the address.

### Docker

1. Copy the unpacked folder to your server. For an encrypted web page enter your domain in `.env` and remove the `#` in front of that line and the next one.
2. `docker compose up -d --build`
3. The admin password is shown once at the first start: `docker compose logs strikers`

Players enter the IPv4 address or the name of the server in the game.

These ports have to be reachable:

| | Ports |
| --- | --- |
| TCP | 80, 28910, 29900, 29901, 29920, for the encrypted web page also 443 |
| UDP | 27900, 27901, 27910 to 27949 |

The detailed manuals are in German: [operation](docs/LIESMICH.txt), [rented server](docs/LIESMICH-VPS.txt), [IPv6](docs/LIESMICH-IPv6.txt) (with an English part).

## Good to know

- The game itself sends without encryption, as it always did: name of the Mii, player number and identifiers of the console. No passwords.
- Without HTTPS, the password of the web page is not encrypted either. Use one that you do not use elsewhere.
- The server stores players, results, bans and a log. The log and the bans can contain IP addresses. If you run a public server, tell your players.
- The protection keeps out ordinary cheat codes and changed files. Who is able to rebuild the mod can get around it.

## Building it yourself

With Docker on Linux or in WSL:

```
sh build.sh
```

Both packages are then in `out`. The small helper for servers without IPv4 (`bridge`) is built on Windows with `bridge\build.cmd`.

| Folder | Content |
| --- | --- |
| `src` | the server, C# without other libraries |
| `bridge` | helper for servers that only have IPv6 |
| `docker` | Dockerfile, compose files and settings |
| `docs` | manuals of the packages |

`src/NetSum.cs` holds the check sum of the mod the server lets in. It is printed when the mod is built.

## Deutsch

Eigener Server für Mario Strikers Charged Football mit der Mod [Strikers Chargedup](https://github.com/Nintold/strikers-chargedup). Mit Lobbys, Ranglisten, Turnieren und einer Webseite zum Verwalten. Server und Mod müssen dieselbe Version haben.

- **Windows** (am besten zu Hause): ZIP entpacken, `Strikers-Chargedup-Server.exe` starten, die angezeigte Adresse im Spiel eingeben. Anleitung: [LIESMICH.txt](docs/LIESMICH.txt)
- **Docker** (gemieteter Server): Ordner hochladen, `docker compose up -d --build`. Anleitung: [LIESMICH-VPS.txt](docs/LIESMICH-VPS.txt)

Beide Pakete stehen im selben [Release](../../releases).

## Credits and license

- Idea, direction and testing: [Nintold](https://github.com/Nintold)
- Program code and manual: written by [Claude](https://claude.com/claude-code), the AI by Anthropic
- The Windows package contains .NET 10 by Microsoft, see [its license](docs/LIZENZ-dotnet.txt)

[MIT license](LICENSE). The screenshots from the game are not covered by it, its pictures belong to Nintendo. Unofficial fan project, not connected with Nintendo, Next Level Games or Wiimmfi.

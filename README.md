# net-lib

[![Tests](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml/badge.svg?branch=master)](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml)

Host-authoritative multiplayer for games: sessions (links, joining, a lobby, passwords, admin), state replication, UDP and Steam links, and a dedicated server.

```
git submodule add https://github.com/DaiCapra/net-lib lib/net-lib
```

Reference the projects you use in `lib/net-lib/src`: `Artmann.Net` (sessions), `Artmann.Net.LiteNet` (UDP), `Artmann.Net.Steam`, `Artmann.Net.Replication`, `Artmann.Net.Server`.

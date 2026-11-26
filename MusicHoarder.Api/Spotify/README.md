# Spotify Web API request handling

Account requests and catalog requests share `SpotifyRequestCoordinator` in one API process. The default combined pace is one wire attempt per second, including retries. This is a conservative starting point that reduces the previous configured pace by 75%; it is not a measured Spotify quota and must not be described as universally safe. No live Spotify traffic was used to select it.

The coordinator's pacing and `Retry-After` cooldown are volatile and local to the process. A restart clears them, and separate API replicas do not share them. Restarting does not recover exhausted Spotify quota; Spotify's own quota window remains in force. Durable or cross-replica coordination is intentionally deferred because the current deployment is single-process and a shared store would add a separate coordination system.

Playlist-list page progress is also in memory, scoped to the owner and captured account revision. It is discarded on process restart or account revision change. Spotify does not provide a playlist-list snapshot id, so a resumed read compares the first page's IDs and total when available. Changes elsewhere in the list during a long pause can still produce a mixed view; a changed first page restarts the read, and pagination is capped to avoid endless churn. Only a fully completed list is cached or returned.

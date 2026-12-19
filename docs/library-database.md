# Library database

The station's database: an SQLite file on the studio computer, or a MySQL / MariaDB server that several studios
(and Aertonn Production on another computer) share. Set the connection under Production → Library → Database
connection. Each workstation keeps its connection locally so it can open the database. Restart the Aertonn apps
on that workstation after changing it. The database holds the music library, the
schedule and advertising traffic, the folders of each category, and the as-run log. The app reads and edits it, and
`aertonn-import` fills the library from the music folders. Other programs may read it and write to it too. This page
is the contract they rely on.

What stays on each computer: its settings (audio devices, the database login…), and, so the station keeps playing
when the database can't be reached, the playout's playlist and a copy of the last schedule it read.

Schema version **38**. The scripts that create the tables are
[`sqlite-1.sql`](../src/Playout.Library/Schema/sqlite-1.sql) and
[`mysql-1.sql`](../src/Playout.Library/Schema/mysql-1.sql), then
[`sqlite-2.sql`](../src/Playout.Library/Schema/sqlite-2.sql) and
[`mysql-2.sql`](../src/Playout.Library/Schema/mysql-2.sql) (cue points), then
[`sqlite-3.sql`](../src/Playout.Library/Schema/sqlite-3.sql) and
[`mysql-3.sql`](../src/Playout.Library/Schema/mysql-3.sql) (stations, and the tables of an earlier log-based design),
then [`sqlite-4.sql`](../src/Playout.Library/Schema/sqlite-4.sql) and
[`mysql-4.sql`](../src/Playout.Library/Schema/mysql-4.sql) (the schedule, traffic, category folders and as-run log;
the earlier design's tables are removed if they are empty), then
[`sqlite-5.sql`](../src/Playout.Library/Schema/sqlite-5.sql) and
[`mysql-5.sql`](../src/Playout.Library/Schema/mysql-5.sql) (categories in a tree, and songs in more than one
category), then [`sqlite-6.sql`](../src/Playout.Library/Schema/sqlite-6.sql) and
[`mysql-6.sql`](../src/Playout.Library/Schema/mysql-6.sql) (the daily playlists), then
[`sqlite-7.sql`](../src/Playout.Library/Schema/sqlite-7.sql) and
[`mysql-7.sql`](../src/Playout.Library/Schema/mysql-7.sql) (events once, on a date), then
[`sqlite-8.sql`](../src/Playout.Library/Schema/sqlite-8.sql) and
[`mysql-8.sql`](../src/Playout.Library/Schema/mysql-8.sql) (music rules: songs' energy, lines' tempo and energy,
templates' artist and album gaps), then
[`sqlite-9.sql`](../src/Playout.Library/Schema/sqlite-9.sql) and
[`mysql-9.sql`](../src/Playout.Library/Schema/mysql-9.sql) (the eight fixed top-level categories and the station's
settings), then [`sqlite-10.sql`](../src/Playout.Library/Schema/sqlite-10.sql) and
[`mysql-10.sql`](../src/Playout.Library/Schema/mysql-10.sql) (voice tracks in the daily playlists), then
[`sqlite-11.sql`](../src/Playout.Library/Schema/sqlite-11.sql) and
[`mysql-11.sql`](../src/Playout.Library/Schema/mysql-11.sql) (the station's users), then
[`sqlite-12.sql`](../src/Playout.Library/Schema/sqlite-12.sql) and
[`mysql-12.sql`](../src/Playout.Library/Schema/mysql-12.sql) (the on-air program's log-in: every user so far gets
`onair`), then [`sqlite-13.sql`](../src/Playout.Library/Schema/sqlite-13.sql) and
[`mysql-13.sql`](../src/Playout.Library/Schema/mysql-13.sql) (what the ERC needs about each song), then [`sqlite-14.sql`](../src/Playout.Library/Schema/sqlite-14.sql) and
[`mysql-14.sql`](../src/Playout.Library/Schema/mysql-14.sql) (when a song may be picked automatically), then
[`sqlite-15.sql`](../src/Playout.Library/Schema/sqlite-15.sql) and
[`mysql-15.sql`](../src/Playout.Library/Schema/mysql-15.sql) (notes for the presenter in the daily playlists), then
[`sqlite-16.sql`](../src/Playout.Library/Schema/sqlite-16.sql) and
[`mysql-16.sql`](../src/Playout.Library/Schema/mysql-16.sql) (the studios, and which one is on air), then
[`sqlite-17.sql`](../src/Playout.Library/Schema/sqlite-17.sql) and
[`mysql-17.sql`](../src/Playout.Library/Schema/mysql-17.sql) (the play history by station), then
[`sqlite-18.sql`](../src/Playout.Library/Schema/sqlite-18.sql) and
[`mysql-18.sql`](../src/Playout.Library/Schema/mysql-18.sql) (a client's sector, a break's longest length), then
[`sqlite-19.sql`](../src/Playout.Library/Schema/sqlite-19.sql) and
[`mysql-19.sql`](../src/Playout.Library/Schema/mysql-19.sql) (live shows), followed by later migrations through
[`sqlite-38.sql`](../src/Playout.Library/Schema/sqlite-38.sql) and
[`mysql-38.sql`](../src/Playout.Library/Schema/mysql-38.sql) (the library-wide sign-in setting), then
[`sqlite-39.sql`](../src/Playout.Library/Schema/sqlite-39.sql) and
[`mysql-39.sql`](../src/Playout.Library/Schema/mysql-39.sql) (the shared studio audio handoff guard). The app creates the tables itself the
first time it opens an empty database, and upgrades an older one, so only the database and a user with rights to
create and alter tables are needed:

```sql
CREATE DATABASE sintoniza CHARACTER SET utf8mb4;
CREATE USER 'sintoniza'@'%' IDENTIFIED BY '…';
GRANT ALL PRIVILEGES ON sintoniza.* TO 'sintoniza'@'%';
```

For other computers to reach it, MariaDB / MySQL must listen on the network, not only on 127.0.0.1 (the default on
Debian and Ubuntu, and put back by some package updates): `bind-address = 0.0.0.0` in
`/etc/mysql/mariadb.conf.d/50-server.cnf`, then `sudo systemctl restart mariadb`; and port 3306 open in the
server's firewall. A user made for `'localhost'` only works on the server itself (`'%'` is any computer). When it can't
connect, use Test in Production → Library → Database connection. This editor is also available on Production's
login screen when the database is unavailable.

## Conventions

- **Times** are UTC text in the form `2026-10-14T18:20:11Z`.
- **Booleans** are `0` / `1`.
- **Paths** are full paths to the file as the studio computers see it. With a shared MySQL library, a studio that
  sees the music under another path (Windows `Z:\`, a Mac's `/Volumes/radio`) translates them itself (Settings →
  Library → This computer's paths); what is kept is always the library's form. Paths are compared exactly
  (case and accents count) and may be up to 760 characters long.
- **Stations.** One library can hold several stations: the music, its categories and folders, and the users are
  shared; each station's schedule, daily playlists, settings, studios, play history and as-run log carry its
  `station_id`. Each computer works for one station (its settings; 1 for now). Another program writing a station's
  data sets `station_id` (1 when there is only one).
- `schema_info` holds `version`. A program that finds a version it doesn't know should not write. The app
  refuses to open a library made by a newer version, so studios sharing one should run the same version.

## Tables

### `categories`

What a song or jingle is for the station. Categories make a tree: *Music › 80s › Rock* is Rock under 80s under
Music. Choosing a category (the library filter, a smart playlist line, fill music) takes in the songs of every
category under it.

At the top there are always the same eight, with a `role`, which the app makes when it opens the library and which
can't be deleted, renamed or moved: **Music** (`music`), **Jingles** (`jingles`), **Promos** (`promos`), **ProgAutor**
(`progautor`: shows recorded outside), **Fillers** (`fillers`), **Redação** (`redacao`: news), **Spots** (`spots`:
adverts) and **Takes** (`takes`: voice inserts). A top-level category of the same name is taken as the fixed one
(Musicas → Music, Ads → Spots…). A station may add its own top-level categories beside them (`role` null), with a
`kind` that says how what they hold is played. Only when a library from before the fixed categories is opened the
first time are its top-level categories moved under the fixed one of their kind (music → Music, jingle → Jingles,
commercial → Spots, other → ProgAutor).

| Column | Type | |
| --- | --- | --- |
| `id` | integer | |
| `parent_id` | integer, null | → `categories.id`: the category it is under; null at the top |
| `name` | text | unique among the categories with the same parent (the app also keeps top-level names unique) |
| `kind` | text | `music`, `jingle`, `commercial` or `other`: how the playout treats the category |
| `color` | text, null | `#RRGGBB`, shown in the app |
| `sort_order` | integer | order in lists |
| `role` | text, null | one of the eight above for the fixed top-level categories; null for the rest |
| `erc_portuguese`, `erc_language`, `erc_nationality` | 0/1, text, text; null | ERC defaults for its songs and the categories under it (see `tracks`); null: as the category above says |

A song's ERC values are its own, or else the first set on its own category or the categories above it, then on the
other categories it is in (and those above them).

### `tracks`

One row per audio file. From schema 37, fresh installs and upgrades use the same column order
in SQLite and MySQL. The track type follows the duration, and Intro 2 and Intro 3 sit beside Intro 1.

| Column | Type | |
| --- | --- | --- |
| `id` | integer | |
| `path` | text, unique | full path of the file |
| `file_size`, `file_modified` | integer, time | size in bytes and last write time; a scan reads a file again only when these change |
| `title`, `artist`, `album`, `genre` | text | from the tags (`''` if none) |
| `year` | integer, null | |
| `isrc` | text, null | for royalty reports |
| `duration` | real | seconds |
| `track_type` | integer, null | explicit type override; null uses folder classification |
| `category_id` | integer, null | → `categories.id`: the song's own category; null = not categorised yet. It can be in others too (`track_categories`) |
| `tempo` | integer, null | 1 (slow) … 5 (fast) |
| `energy` | integer, null | 1 (calm) … 5 (lively) |
| `voice` | text, null | `male`, `female`, `duo`, `group` or `instrumental` |
| `language` | text, null | the language it is sung in: `pt-PT`, `pt-BR`, `en`, … (`pt` is taken as `pt-PT`) |
| `enabled` | 0/1 | 0 = never picked automatically (rotation) |
| `not_for_web` | 0/1 | 1 = plays as usual, but the website, the now-playing files and FTP uploads keep what they showed before it (from schema 20) |
| `missing` | 0/1 | 1 = not found, but kept (only when the row can't be deleted). A scan takes files that are gone out of the library: deleted files, and every song of a deleted folder. Moved and renamed files are followed and keep their row |
| `added_at`, `updated_at` | time | |
| `search` | text | what search matches against. **Insert `''`**: the app fills it in (lower case, accents removed) when it opens the library |
| `cue_in`, `intro`, `intro_2`, `intro_3`, `outro`, `mix`, `cue_out` | real, null | cue points in seconds from the start of the file; null = not set (see the README) |
| `erc_portuguese` | 0/1, null | ERC: Portuguese music (Lei da Rádio art. 41.º); null: as its categories say |
| `erc_nationality` | text, null | ERC: the performer's country, as the ERC's code (`045` = Portugal); null: as its categories say |
| `erc_release` | text, null | ERC: first edition, `yyyy-mm-dd`, `yyyy-mm` or `yyyy`; null: the `year` |
| `play_from`, `play_until` | text, null | `yyyy-mm-dd`: picked automatically only from / until that day (null: no limit) |
| `play_days` | text, null | 7 characters, Monday to Sunday, `1` = may be picked (null: every day) |
| `play_hours` | text, null | 24 characters, 00h to 23h, `1` = may be picked (null: every hour) |
| `max_day`, `max_week` | integer, null | picked automatically at most this many times a day / a week (Monday to Sunday) |
| `cues_auto` | 0/1 | 1 = the cue points were made by auto cue (from the sound), not set by hand: used only by stations with auto cue on, and replaced by a hand edit; set it to 0 when your program sets cue points (from schema 30) |
| `cues_auto_size` | integer, null | the file's size (bytes) auto cue's cue points were made for: another file under the same path (`file_size` different) has them made again (from schema 30) |
| `cues_updated_at` | time, null | when the cue points were last set or cleared, by the **database server's** clock; null = never |

The app reads the cue points of files whose `cues_updated_at` changed every 30 seconds. A program that changes cue
points must set `cues_updated_at` to the server's current UTC time in the same form
(`DATE_FORMAT(UTC_TIMESTAMP(), '%Y-%m-%dT%H:%i:%sZ')` in MySQL, `strftime('%Y-%m-%dT%H:%M:%SZ', 'now')` in
SQLite), or the studios won't see the change until they restart.

The nullable `track_type` column overrides folder classification. A null value uses the folder-based type.
Map the source program's codes to these Aertonn values when migrating an existing library.

| Value | Type | Value | Type |
|---:|---|---:|---|
| 0 | Music | 14 | Weather |
| 1 | Jingle | 15 | Traffic |
| 2 | Commercial | 16 | Package |
| 4 | Program | 17 | Sound |
| 5 | Voice track | 18 | Trailer |
| 7 | Sweeper | 19 | Promo |
| 8 | Other | 20 | Sponsor |
| 9 | Variable-duration file | 21 | Drop |
| 10 | Podcast | 22 | Station ID |
| 11 | Request | 23 | Bed |
| 12 | News | 24 | Instrumental |
| 13 | Teaser | 25 | Show |
| | | 26 | Comedy |

Stream (3) and Pause (6) are reserved for playlist entries.

### `excluded_tracks`

The `path` primary key uses the same path format as `tracks.path`. Removing a file from the Production library list
records its path here so scans and tag refreshes skip it. Importing the file directly removes its exclusion.

### `plays`

Every item that went on air: the as-run history. Rotation rules (artist and title separation) and reports use it,
each station its own plays.

| Column | Type | |
| --- | --- | --- |
| `id` | integer | |
| `track_id` | integer, null | → `tracks.id` when the file is in the library |
| `path`, `artist`, `title` | text | as played, so the history stays readable if the track is deleted |
| `started_at` | time | when it went on air |
| `source` | text | `playlist` or `cart` |
| `station_id` | integer | the station that played it (from 17; earlier plays are station 1's) |
| `log_item_id`, `ended_at`, `kind` | | from schema 3, not used |

### `track_categories`

The other categories a song is in, besides its own (`tracks.category_id`): a song can be in Gold and in 80s. Writers
that only set `tracks.category_id` stay correct: a song is in a category if either says so.

| Column | Type | |
| --- | --- | --- |
| `track_id` | integer | → `tracks.id` (rows go with the track) |
| `category_id` | integer | → `categories.id` (rows go with the category) |

### `category_folders`

The folders given to a category (Settings → Library → Categories…, right-click a folder, or Aertonn Import): their
songs are in it, and new songs found there by a scan get it too. When folders are inside one another
(`Music` and `Music/80s`), a song gets the category of the deepest folder it is in.

| Column | Type | |
| --- | --- | --- |
| `path` | text, key | the folder, as the studio computers see it |
| `category_id` | integer | → `categories.id` |

### `as_run`

What went on air, with its start and end: what the reports (music for royalties, proof of broadcast for
advertisers) are made from. Each studio also keeps its own CSV files and puts in later what the database missed.

| Column | Type | |
| --- | --- | --- |
| `id` | integer | |
| `station_id` | integer | → `stations.id` |
| `started_at`, `ended_at` | text | local time, `yyyy-MM-ddTHH:mm:ss`; `ended_at` null if the app stopped while it played |
| `type` | text | `Music`, `Jingle`, `Advert`, `Stream`, `Programme` |
| `source` | text | `playlist` or `cart` |
| `event`, `advertiser` | text | the scheduled event or ad break (`Anuncios 10:59`), and whose advert it is |
| `artist`, `title`, `album`, `composer`, `label`, `isrc`, `year` | text | from the file's tags |
| `file` | text | the file played; `station_id`, `started_at` and `file` together are unique |

### `listeners`

How many listened to the stream, minute by minute (schema 25): the studio on air reads it from the Icecast or
Shoutcast server's public statistics every minute, when Aertonn Production → Station settings → Streaming → Count the
listeners is on. Aertonn Production shows them hour by hour beside what played.

| Column | Type | |
| --- | --- | --- |
| `station_id` | integer | → `stations.id` |
| `minute` | text | local time, `yyyy-MM-ddTHH:mm`; with `station_id`, the key |
| `listeners` | integer | the listeners then (several mount points added up) |

## The station's settings

`station_settings` (one row per station): `settings` is a JSON object with what every studio shares — station name,
logo (base64), crossfades, loudness, silence detection, fill music, time signal, RDS texts, website now playing,
alerts, streaming server, `Listeners` (`Enabled`, `Server`, `Mounts`), cartwalls, the library's other folders, and for the ERC its `ErcAlias` (the program
service's name in the ERC's file), `ErcCountries` (`Name`, `Code` — the ERC's code — and `Eu`) and `ErcPlan` (the daily
playlists are made to meet the quotas), and the `Takes` (`Folder`, `Latitude`, `Longitude`) — saved by Aertonn Production; `version` goes up
by one on every save and the playouts read it again; `updated_at` (UTC) and `updated_by`. What belongs to one
computer (sound cards, microphone, the database login, keys) stays in that computer's settings file.

## Stations

`stations`: the stations in the library (`id`, `name`, `time_zone`, `active`). The music (tracks, categories, folders)
and the users are shared; everything else is the station's own, by `station_id`: its schedule and seasons, daily
playlists, settings and cartwalls (`station_settings`), studios, play history and as-run log. Each computer's on-air
program works for one station (its Settings → General → Station; 1 by default), and Aertonn Production for the one chosen
in it (Station → Work on). A new station (Station → New station…) starts with a copy of the station's settings it
was made from (its stream server, RDS PS and website upload blank) and an empty schedule. The name follows the station name in its settings.

## Users

`users`: who may log in to the on-air program, Aertonn Production, Aertonn Import, a playout's Settings and the web remote — the same in
every studio.

| Column | Type | |
| --- | --- | --- |
| `id` | integer | |
| `name` | text | unique, compared without case |
| `password_hash` | text | `iterations$salt$hash`: PBKDF2-HMAC-SHA256, salt and hash in base64 (16 and 32 bytes) |
| `permissions` | text | comma-separated: `onair`, `library`, `programming`, `voice`, `traffic`, `station`, `users`, `computer`, `remote`, `stream` (starting and stopping the stream by hand; schema 26 gave it to those with `station` or `computer`) |
| `enabled` | bool | 0: can't log in |
| `stations` | text | the station ids it may work on, comma-separated (from schema 24); `''` = every station. A program for another station refuses its login |
| `last_login`, `created_at` | text | UTC |

When the table is empty the app adds **admin** (password `admin`, every permission) and **dj** (password `dj`,
`onair`, `voice` and `remote`). A program that adds users must write the hash in the same form; it must never store a
password as it is.

## The schedule

What the schedule program (Aertonn Production) edits, for each station (`station_id`; one station, 1, for now).
It saves everything at once, as a new version in `schedule_versions`; the playout reads it again when the version
changes. Ids are text (`CHAR(36)`, a GUID). Days: `weekday` 0 = Sunday … 6 = Saturday; times `HH:mm:ss`; dates
`yyyy-MM-dd`.

| Table | |
| --- | --- |
| `schedule_entries` | `type` `event` (a file, the newest file in a folder, or a stream at set times), `break` (an ad break), `playlist` (an hour template) or `show` (a live show: `presenter`, `show_minutes` from each time, `notes` for the presenter, MySQL `NULL` = none); `name`, `enabled`, `start_mode` (`Soft`, `Hard`, `EndAt`), `max_delay_minutes`, `max_early_minutes` (soft: may start that early, from schema 23), `lock_level` (`Free`, `Movable`, `Locked`); for events `path`, `stream_minutes`, `max_age_minutes`; for hour templates `artist_hours` (0 = the playout's artist rest time), `album_hours` (0 = no album rule), `max_slow_in_row` (songs of tempo 1–2; 0 = any); for breaks `max_seconds` (the longest it should be; 0 = no limit); for hour templates `season_id` (→ `seasons.id`, from schema 22; NULL = all year); `position` keeps the order of the lists |
| `schedule_slots` | `entry_id`, `weekday`, `time`: when each entry runs, every week (for an `EndAt` break, when it ends) |
| `schedule_dates` | `entry_id`, `at` (local `yyyy-MM-ddTHH:mm:ss`): when an entry runs once, besides its weekly times (e.g. a stream put in a day's playlist) |
| `event_series` | an event's series (from schema 21): `entry_id`, `weekday` (0 Sunday … 6 Saturday: every week on that day) or `date` (local `yyyy-MM-dd`: only that day), `path` (a file, a folder or a stream). On a day, the event plays the file for that date, else the one for that weekday, else its own `path` (empty: nothing that day) |
| `seasons` | a station's seasons (from schema 22): `id`, `station_id`, `position`, `name`, `starts_on` and `ends_on` (`MM-dd`, every year; `ends_on` before `starts_on` runs over the new year). At an hour, a template of a season that is on wins over an all-year template placed there; a season's template is left out on other days |
| `break_parts` | a break's running order: `position`, `kind` (`Jingle`, `Section`), `path` of a jingle, `section` name, `only_with_adverts` (a section opener) |
| `playlist_lines` | an hour template's lines, in `position` order: `source` `Category` (`category_id`, `category_name`, `kind`; `tempo_min`, `tempo_max`, `energy_min`, `energy_max`: the songs it may pick, null = any) or `Folder` (`folder`) or `Take` (`folder`: `take:time`, `take:temperature` or `take:time+temperature`, put together by the playout when it goes on air) |
| `ad_clients` | advertisers: `name` (on the proof of broadcast), `enabled`, `sector` (line of business: two clients of the same sector aren't put back to back in a break; `''` = none) |
| `ad_campaigns` | a client's campaigns: `name`, `enabled`, `starts_on` and `ends_on` (null = no limit), `section` of the break they go in (`''` = its first), `place` (0 automatic, 1–5 from the start of the section, 6–10 at its end) |
| `ad_campaign_files` | a campaign's adverts (they take turns): `position`, `path` |
| `ad_placements` | where a campaign plays: the break at `time`, every week on `weekday`, or only on `date` |
| `schedule_state` | `entry_id`, `last_started`: when the playout last started each event and break (local time), so a restart doesn't start it again; not touched by a save |
| `schedule_versions` | `station_id`, `version`, `updated_at` (UTC), `updated_by`: a save over a newer version is asked about first |

## The daily playlists

Made ahead of time from the hour templates by the playout and by Aertonn Production (its Daily playlists tab), which also edits them; the
playout plays them. One row per hour in `plan_hours`, its items in `plan_items`. Ad breaks and events aren't stored
here: they come from the schedule, as booked at air time. Hours are local times `yyyy-MM-ddTHH:00:00`.

| Table | |
| --- | --- |
| `plan_hours` | `station_id`, `hour_start`; `template_id` (the hour template it was made from, null: none), `signature` (that template's lines then: when it changes, an hour not `edited` is made again), `generated_at` (UTC), `generated_by` (the computer), `edited` (1: changed by hand, never made again by itself), `note` (from 15: a note for the presenter about the whole hour, kept when the hour is made again; null: none) |
| `plan_items` | an hour's items in `position` order: `kind` (`music`, `jingle`, `commercial`, `programme`, `voice`), `path` (a take: `take:…`, see `playlist_lines`), `title`, `artist`, `seconds` (how long it plays before the next starts), `track_id` (→ `tracks.id`, null if not in the library), `line` (the template line it came from, 0 = first; null: put in by hand), `category_id`, `optional` (1: at the end of the hour, played only if there is time); for a voice track (`kind` `voice`) `overlap` (seconds it starts before the item before it ends, over its ending) and `follows` (1: it belongs to the item before it — removed, moved and skipped with it); `note` (from 15: a note for the presenter about this item, shown on air before and while it plays; null: none) |

Another program may write an hour (its row and items in one transaction) and set `edited` to 1 so it isn't made
again. Hours from two days back are removed by the playout.

## The studios (which computer is on air)

From 16. Every computer running Aertonn Broadcast for the station writes its row in `studios` every 2 seconds; one of
them has `on_air` = 1 and plays, the others are standby (silent, ready). A standby one goes on air when the
operator presses **Take on air** there, or by itself when the one on air hasn't been seen for a while (its Settings);
the one that finds another on air in its place goes standby.

| Column | |
| --- | --- |
| `station_id`, `computer` | the station and the computer's name (the key) |
| `seen_at` | when it was last seen running (UTC, `yyyy-MM-ddTHH:mm:ssZ`, the database server's clock) |
| `on_air` | 1: this one is on air (one per station) |
| `since` | when it went on air (UTC; null: standby) |
| `playing` | what it is playing, `Artist - Title` (empty: nothing) |
| `streaming` | from 26: 1 it is streaming (or trying to), 0 not, null not known yet (starting, or an older version); a standby computer that goes on air in its place streams if the one on air said 1 |
| `version` | its Aertonn Broadcast version |

A computer takes the air in one transaction: it locks the station's rows (`SELECT … FOR UPDATE`), checks that none
is on air or the one on air hasn't been seen for long enough, then sets `on_air` = 0 on the others and 1 on its
own. Another program may read this table (to show which studio is on air) but shouldn't write it. Standby studios
not seen for 30 days are removed. A library in an SQLite file is one computer's: it is always on air.

## Adding music from another program

Insert into `tracks` with at least `path`, `title`, `artist`, `duration`, `added_at`, `updated_at` and
`search = ''`. Set `file_size` and `file_modified` too if you can. Otherwise `aertonn-import` reads the file again the
next time it scans that folder, keeping its id, category and attributes.

## aertonn-import

```
aertonn-import                          scan the folders set in Settings → Library into the app's library
aertonn-import /music /jingles          scan these folders
aertonn-import --db /path/library.db …  an SQLite library file
aertonn-import --mysql user:password@server[:port]/database …
aertonn-import --stats                  what is in the library
```

Only new and changed files are opened, and only their tags and headers are read, so it can run every few minutes
from cron or Task Scheduler (the app also scans by itself; see Settings → Library). Several scans at once, for
example from studios sharing a MySQL library, are safe. Files that are gone are taken out of the library, and so are
all the songs of a folder that was deleted (it is gone while the folder it was in is there). A folder that can't be
reached (a drive or network share that isn't connected: the folder above it is gone too, or it is there but empty) is
skipped, and nothing in it is removed.

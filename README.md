# Aertonn

Aertonn combines the Irish words *aer* (air) and *tonn* (wave). The name evokes the airwaves that carry a radio broadcast.

Aertonn is a fork of [Sintoniza Radio Automation Software](https://github.com/BrixSat/Sintoniza-Radio-automation-software) by César Araújo and contributors.

The suite includes **Aertonn Broadcast** for on-air playout, **Aertonn Production** for production, **Aertonn Rec** for
recording, **Aertonn Tempo** for the studio clock, **Aertonn Online** for stream sending, and **Aertonn Import**
for adding audio to the library.
A broadcast radio automation / playout app for **Linux, macOS and Windows**, with the same look on all three.
It is built in C# with [Avalonia](https://avaloniaui.net/) and uses the [BASS](https://www.un4seen.com/) audio
engine for decoding, mixing and streaming.

![Main window](docs/screenshot.png)

> **Status:** in use, still growing. It plays a playlist on air with crossfades, fires jingles from a cartwall,
> streams to Icecast/Shoutcast, plays events and ad breaks at set times, makes each hour's playlist from hour
> templates and music rules ahead of time (Aertonn Production), takes voice tracks, levels loudness, sends now playing to
> an RDS encoder and the station's website, keeps a music library, play history and as-run log (music reports, ERC
> quotas and proof of broadcast), records what goes out (Aertonn Rec), and guards against dead air. What comes next
> is in the [Roadmap](#roadmap).

## What's changed from Sintoniza v1.2.32

Aertonn forked from the upstream commit immediately after version 1.2.32. [View the fork point](https://github.com/BrixSat/Sintoniza-Radio-automation-software/commit/97d459187fe05b548d44da34d21b05d08af8c2c4).

- **Aertonn Broadcast** is the on-air app. **Aertonn Production** is the station and library app. The suite's
  executables, installers, and manuals use the Aertonn names.
- **Audio and startup.** The playback buffer is configurable in **Settings → Audio**, with a 50 ms default.
  This eliminates the much-perceived and unnecessary buffer-induced delay in WASAPI.
  The option to resume playback in Auto at startup is on by default.
- **Deck and playlist.** Double-click the on-air waveform to seek. The optional waveform blend previews the
  next file and its cue points, and updates as the playlist changes. The deck scrolls through the handoff.
  Zoom the scrolling waveform with the mouse wheel or set separate Solo and Deck zoom levels in **Settings → Screen**.
  Zooming out shows more seconds and slows the movement on screen. **Reduce waveform motion** fixes the waveform
  in place and moves the playhead in both modes. The waveform shows average energy with a faint peak outline and
  leaves space above and below loud sections.
  **INTRO (S)** shows each track's intro cue. **Repeat** loops the track on air with a crossfade.
  The last track or the track before a playlist pause plays through to Cue Out.
- **Three-deck mode.** Enable **Settings → Audio → Use Decks A, B and C** to rotate playlist tracks across three
  decks. Set a device and stereo pair for each deck. Each has its own waveform and cue markers, and uses the same
  segue settings as the solo player. The stream still carries all decks and the cartwall.
  Drop a library track or playlist row on a deck to queue it ahead of ordinary tracks. Playlist rows move with
  their deck assignments. Auto and Assisted play deck drops at the next segue in load order.
  Switching between solo and Deck mode keeps the current track on its existing output through the transition.
- **Playlist controls.** Click **CUE** to edit that track's cue points. Double-clicking the on-air row leaves playback
  running. **Settings → Playlist** can keep played rows when you clear the queue. The setting is off by default.
  The **ETA** column shows each upcoming item's estimated time until it starts, with the next item at `+00:00`
  when stopped. The main **Play** button follows the queue from the top on a fresh playlist. Planned hour dividers
  remain visible while stopped or paused. Broadcast asks for confirmation before you close its window.
- **Library preview and cue editing.** Select a library track and click **PFL** to audition it on a separate Preview
  output configured in **Settings → Audio**. Drag a cue line to move it, or type a cue time to update the waveform
  as you go. The cue editor can zoom to a half-second view and move the playhead in 10 ms increments. Its rewind
  button jumps to the start of the file, and each cue's play button auditions from that cue's exact time.
  The Library and Playlist show the file format and encoded bitrate, for example **MP3 320 kbps**.
- **Library connection retry.** If the database is unavailable at startup, click **Retry connection** in the Library
  once it is back. Broadcast also keeps retrying automatically.
- **Date and time display.** In Broadcast, use **Settings → Screen** to choose time, long date, and short date
  formats. Each has a live preview and defaults to your computer's regional format. Pick a preset or enter a
  custom .NET pattern. **Broadcast clock date** chooses which date style appears below the station clock.
  Production and Tempo read the same workstation preferences when they open. Long dates appear at their main
  clocks, and short dates appear in date pickers and compact displays.
- **DJ modes.** Auto advances and counts plays toward rotation. Assisted works the same as Auto but doesn't automatically
  load up rotations into the playlist. Manual is fully self-operated and does not advance the playlist automatically.
- **File drops and auto cue.** Drop files onto the playlist at the target position. Enable the category prompt if you
  want to choose categories and import options for new files. Imports and files loaded from playlists are analyzed
  for cues automatically. A small local vocal detector marks the first confident vocal as **Intro** and leaves
  it blank when it finds none. Use **Auto cue points** on selected library tracks to fill existing cues in bulk.
  Manually marked intros are kept. The station's **Auto cue** setting controls whether generated cues are used on air.
  Drop files into Library to choose or confirm categories. A file can belong to several categories.
- **Cartwall.** Tiles show waveforms and trim leading and trailing silence. Drop files onto tiles in Broadcast.
  Cartwall edits push both ways between the apps, with polling as a fallback for shared libraries.
- **Workstation preferences.** Search categories by name or parent path in a dropdown that keeps its width as you scroll. Broadcast
  and Production remember window size and maximized state. In Production, **File → Broadcast sign-in preferences…**
  sets Broadcast's default DJ and optional automatic sign-in. Production itself requires a qualified user login.
- **Data and backups.** Aertonn migrates local data into the **Aertonn** app data folder. The default database
  backup destination is its **backups** subfolder.

## Features

- **Window layout** remembers each main window's size and maximized state separately in Broadcast and Production.
- **On-air deck**: title and artist, the album cover (when the file has one), a scrolling waveform with a playhead, a full-track overview with the
  crossfade zone marked, elapsed/remaining time (turns red in the last 10 s), and the next item. Enable **Blend deck waveforms during track mixes** in Settings → Screen to see the next queued file's waveform approaching the Mix point. The preview follows playlist edits and glides into the incoming track.
- **Status lamps and the ON AIR sign**: in the status bar, a lamp for the studio, stream, listeners (with their number), RDS, website, Aertonn Rec,
  library, today's daily playlists, dead air, the mic, GPIO and alerts (point at one for what it is doing, click it for
  its settings; or a panel under the deck that says it); a red **MIC LIVE / ON AIR** sign above the meters while the
  mic is open (the MIC button or the desk's mic fader by GPIO) or a live show or input is on air, also on a GPIO output
  for a real studio lamp; and **big counters** to read across the studio. Each is chosen per computer (Settings → Screen).
- **Transport**: Play, Pause, Next (crossfades straight away) and Stop. The button for the current state lights up,
  and Next flashes on every track change. **Adverts are protected**: while one is on air, Next, Pause and Stop
  (and putting another item on air) ask first, and only a click on the button in that question does it, so a paid
  spot isn't cut by accident but still can be in an emergency. The mode button cycles through **AUTO**, **ASSISTED** and **MANUAL**.
  Assisted advances through the queued playlist and honours pause entries. It leaves loading rotations to Auto.
  Manual waits for you to start the next item. In Manual each
  song in the playlist has a **▶** that puts it on air straight away, and the song on air a **fade-out** button
  (it fades out over 3 seconds and the next waits).
- **Playlist**: drag and drop from the built-in music browser or your file manager. Files queue at the cursor by default. In Settings → Playlist, enable **Ask for categories and import options for new files dropped on the playlist** to choose those options before the new file is added. Drag rows to reorder. The playlist shows
  estimated start time for each item, played/on-air/next markers, a type icon (music, jingle, commercial, stream,
  programme), a tag on items put there by a scheduled event or ad break, and an on-air row that fills from left
  to right as the track plays. Everything that isn't a song has its own background: ad breaks green, jingles and
  promos purple, programmes and news blue, streams teal; each can be changed in Settings → Playlist. Played items
  show when they went on air (kept across a restart), and a line marks where each hour starts, before and after
  the item on air. **This hour** (on by default) shows the hour before, this hour and the first 30 minutes of the
  next (Settings → Playlist), and the item on air; off, everything still to play. Either way, what played before
  the hour before isn't shown (Reports has it). The item on air is kept at the top of the list; scrolling away
  stops that until the next item goes on air, and **On air** (or **This hour**) jumps straight back to it. M3U
  open/save.
- **Pauses in the playlist**: **Pause…** puts in an item with no sound, for a set time or until Next, while the
  presenter talks. Its title is what to talk about: shown in the playlist, on air and in the notes when it is next,
  never on RDS, the website or the stream. No crossfade into or out of it; dead-air detection leaves it alone.
  Right-click → *Edit pause…* changes it before it plays. Saved with the playlist and in M3U files.
- **Internet streams in the playlist**: put another station's stream in the playlist (**Stream…**) for a set time
  (it crossfades into the next item when the time is up) or until you press Stop or Next. It connects a few seconds
  before it is due, so there is no dead air, and if the stream drops the playlist moves on. Saved with the playlist
  and in M3U files (`#EXTINF:-1` means until Stop).
- **Music library**: a database of the station's music, an SQLite file or a shared MySQL / MariaDB server
  (Settings → Library). Beside the playlist, tabs show the **CARTWALL**, the **LIBRARY** and the **FOLDERS**. The
  library tab (Ctrl/Cmd+F) searches every song's artist, title, album and file name as you type, ignoring case and
  accents, in a table (title, artist, year, category, length), and filters by category: Current, Recurrent, Gold,
  Jingles, IDs, Promos, Ads, or your own (the ✎ button next to the filter, or Settings → Library → Categories,
  adds, renames, recolours, orders and deletes categories). Double-click or Enter adds a song to the playlist and
  shows it there. **Categories make a tree** (*Music › 80s › Rock*): choosing a category anywhere takes in the ones
  under it. **A song can be in several categories**: its own, and others it is also in (right-click → Also in).
  The category picker in Library and the file import dialog has its own search. It sizes the open list to its
  longest label within the screen and keeps that width while you scroll or search. Use the arrow keys and Enter
  to choose a result. In Library, drop new files to open import choices, or select a category first to import
  into it after confirmation. Adding a track to another category keeps its existing memberships.
  **Each category can have folders**: their songs (subfolders too) go in it, and so do new songs put there later;
  a folder added there is scanned by the library by itself.
  Right-click sets the category, tempo, voice and language of one or many songs. On the **Folders** tab, right-click
  a folder → Category puts all its songs (subfolders too) in a category, and new songs found there by a scan get it
  as well. The folders of categories (from Aertonn Import or the categories editor) are scanned and watched too,
  on every studio sharing the library. Songs whose files are deleted, and all the songs of a deleted folder, are
  taken out of the library by the next scan (a drive or share that isn't connected is left alone); fill music and
  the daily playlists pass over a file that isn't there. **Scan** adds new music and
  follows moved or renamed files, keeping their category, cue points and history. The app also scans by itself:
  a minute after it starts, every hour, and shortly after files in the music folders change (all adjustable in
  Settings → Library). Every item that goes on air is written to the play history. Studios sharing a MySQL
  library share categories, cue points and history. Run `AertonnImport.exe` on Windows or `aertonn-import` on Linux
  to scan from the command line. The
  tables are documented for other programs in [docs/library-database.md](docs/library-database.md).
- **Aertonn Import** — a separate program (its own entry in the app menu / Start menu, or
  `aertonn-broadcast --import`) that brings a folder of audio into the library in categories. Choose the folder, the
  category (new or existing, at the top or under another one), and whether the folders inside it become
  sub-categories, 1 to 3 levels deep (`Music/80s/Rock` → *Music › 80s › Rock*). **Preview import** shows the
  categories it will make, which are already there, and how many files go in each, how many are in the library
  already and how many are in another category, before anything is changed. Songs already in another category
  keep it and are also in the new one, move to it, or are left alone (your choice). **Import** makes the
  categories, reads the songs into the library, puts each in its category, and keeps every folder for its
  category so songs put there later get it too. It can be stopped and run again.
- **Daily playlists** — the **Daily playlists** tab of Aertonn Production (or `aertonn-production --playlists` to
  open on it): place hour templates for your shows on the calendar (Playlists tab), then build each hour song by
  song or let your rules fill it. **Seasons** (summer, Christmas: days of the year, every year) have templates of
  their own that play on those days instead of the all-year ones. Each hour is made ahead of time from the hour template placed there: its lines in
  turn, until the hour is full with the ad breaks and events booked in it, keeping songs and artists apart (the rest
  times of fill music, counting what played and what is planned) and never the same artist twice in a row while
  another can play; songs whose file is gone are passed over. A template's **targets for the hour** ask for at
  least or at most so many songs of a category an hour, or at most so many in a row ("at least 4 Portuguese", "no two
  80s together"); an hour that misses one says so. Today and the next 2 days are always made (Settings →
  Playlist), and an hour whose template changed is made again within minutes, unless it was changed by hand or is
  about to play. The tab shows a day's 24 hours and, for each, every song and jingle in order with its start
  time and where it came from, and the ad breaks (each advert with its client, as booked now) and events in their
  place, with the hour's total. **Another song** replaces a song with another from the same template line;
  ▲ ▼ and Remove change the order; double-click a song in the library beside it to put it in. **Listen** (▶, a
  double-click, or Space) plays the selected item or a library song (right-click → Listen) on the **Preview** output
  only (Settings → Audio): the manager never opens the on-air cards, and warns if Preview is set to the on-air one.
  The **mix editor** (Mix editor…) shows the whole hour on a time line with each item's waveform where it starts:
  drag an item to start it earlier over the end of the one before (this hour only), hear the hour from anywhere
  through every join on the Preview output, and double-click a join for the segue editor.
  **Edit tags…** (or right-click a library song) writes title, artist, album… in the file; the library and the planned
  hours follow, and a song that is on air right now is refused until it has finished. An hour changed by
  hand (✎) is never made again by itself; **Make this hour again** / **Make the day again** do it on purpose.
  The last item or two of each hour are **optional**. **On air**, the playout plays only these playlists: it puts
  each hour in the playlist about half an hour before it plays (an empty playlist in AUTO gets the hour from the
  item planned for now), and near the end of each hour it keeps time: when the next hour would start late it
  drops an optional item, when it would start early it adds a song, so each hour starts on time. The host can
  still change the playlist on air (adverts stay protected); the plan stays as it was and the as-run log has what
  really played. With no template in an hour, or the database out of reach without a copy, fill music plays (the
  playout keeps a copy of the next day of plans for when the database can't be reached).
- **Everything in the database**: the schedule (events, ad breaks, hour templates, clients and campaigns), the daily playlists, the
  folders of each category and the as-run log are in the library database, with the music. With MySQL, Aertonn
  Production can run on another computer (the commercial department) and the studio picks up a save within seconds.
  If the database can't be reached, the playout carries on with its copy of the last schedule and its own as-run
  files, and puts in what the database missed when it is back. The first start with this version moves an older
  `schedule.json` into the database. The tables are in [docs/library-database.md](docs/library-database.md).
- **Folders**: folder tree plus a filterable file list. Double-click to add, or right-click → *Play next*.
- **Cue points**: mark the usual radio markers on any file: **Cue In** (start), **Intro** (talk-over until the
  vocals), **Outro** (start of the ending), **Mix** (where the next item starts while this one finishes) and
  **Cue Out** (stop). Playback, lengths, start times and the waveforms follow them, and an INTRO / OUTRO countdown
  appears above the waveform for talking over. The playlist's **INTRO (S)** column shows the intro cue point in
  seconds from the start of the file. Double-click either waveform in Broadcast to jump to the point under the
  cursor. The file stays within its Cue In and Cue Out. See [Cue points](#cue-points).
- **Tag editor**: right-click a playlist item or a file in the music browser → *Edit tags…* (Ctrl/Cmd+T) to
  change title, artist, album, genre, year, track number and comment, and to set or remove the cover picture
  (choose a JPEG/PNG or drop one on it). MP3s get ID3v2.3 tags; FLAC, OGG, M4A and WAV work too. The file on air
  can't be edited until it has finished playing.
- **Cartwall**: 12 instant buttons that play over the music. Each cart shows its waveform and playable length.
  The countdown and progress fill follow the waveform during playback, with leading and trailing silence trimmed.
  Drop an audio file on a tile in Broadcast to assign it. Right-click a tile to assign or clear its file.
  Production and Broadcast push cartwall changes to each other. SQLite uses loopback. Shared MySQL or MariaDB libraries
  use direct UDP with a 30-second recovery check. Update the apps together when you upgrade a shared library to schema 33.
- **Several stations in one library**: the music and the users are shared; each station has its own schedule,
  daily playlists, settings, cartwalls, studios and history. Aertonn Production makes stations (Station → New station…,
  starting from a copy of the settings, without the stream server, RDS name or website upload) and works on one at a time (chosen in its log-in, or Station → Work on, still logged in), without moving a studio's
  on-air program; each studio chooses the station it puts on air (Settings → General → Station). A user can be
  limited to some stations (Users). Each station has its **time zone** (Station settings; each computer's own by
  default): its schedule, time signal, clock, logs and reports go by the station's time, whatever the clock of the
  studio or server playing it says.
- **Users and permissions**: the on-air program, Aertonn Production, Aertonn Import, the playout's Settings and the web
  remote log in with the station's users (kept in the library, the same in every studio; passwords only as a salted PBKDF2 hash). Each user
  gets what they may do — on air, library, programming, voice tracks, traffic, station, users, this computer's settings, web
  remote — and Production shows them only those tools. A new library has **admin** / **admin** (everything) and **dj** / **dj**
  (on air, voice tracks and the web remote); Production's Home reminds you to change those passwords. The on-air program
  opens locked behind its log-in — what is on air carries on, and in AUTO it starts playing by itself — and
  **Log out** locks it again. Choose **Sign-in preferences…** beside **Log out** in Broadcast, or **File → Broadcast
  sign-in preferences…** in Production, to configure Broadcast on this computer. You can prefill the account or
  turn on automatic sign-in by entering the selected DJ's password. Production requires its own login at startup.
  Closing Broadcast keeps the preference. **Log out** locks the session and turns off automatic sign-in.
  Clear **Sign in automatically on this computer** to turn it off or choose **No default account** to clear the account.
- **ERC quotas (Portuguese music)** (Aertonn Production → Programming → ERC quotas): the Lei da Rádio's quotas for a period —
  at least 30 % Portuguese music, of it 60 % in Portuguese by EU performers and 35 % recent — over the whole month and
  Monday–Friday 7–20h, from what went on air and the daily playlists still to play, with the songs still to classify;
  and the monthly XML file for the ERC's portal. Songs are classified one by one or through their category's defaults,
  and the daily playlists are made to meet the quotas hour by hour.
- **Song restrictions**: a song only between two dates, on some days, at some hours, at most N times a day / a week —
  kept by the daily playlists and fill music.
- **Takes**: the time and the temperature (from Open-Meteo) put together from recorded files (HRS10 + MIN15, TMP18)
  the moment they go on air; a take line in an hour template.
- **Shows** (Aertonn Production → Shows): a show has a name, a presenter, a length and notes, is **live** (a presenter
  in the studio) or **automated** (it only names that part of the day), and is placed on the week like an event; the
  show and presenter go to RDS and the website. A live one asks whoever is logged in on air whether they are
  presenting it (a bar over the playlist and the **presenter view**, which opens): **I'm here** puts Broadcast in ASSISTED
  (automatic advance through the queued tracks) until the show ends or they log out, then AUTO again and, if nothing is
  on air, the playlist starts. Nobody logged in, nobody saying so, or **Keep AUTO**: AUTO goes on, with an alert when
  nobody said so in 2 minutes. Production warns about shows that start again before they end, two shows at the same time
  and a live show without a presenter (on the Shows page, when saving, on Home and in tomorrow's check). Ad breaks
  and events play as usual.
- **Presenter view** (opens with a live show, or **Presenter view** above the playlist): a large, simple screen —
  the show and how long until it ends, what is on air with its time left and a **TALK UP** countdown to the Intro
  marker, the next three items, the notes (the item's, a pause's, the show's), countdowns to the next break and
  the top of the hour, the requests waiting, and big PLAY, NEXT and STOP buttons.
- **Listener requests** (**Requests…** above the playlist, or ♥ in the web remote): whoever takes a phone call or
  a message finds the song in the library and writes who it is for and their message. The presenter puts each one
  on next (who it is for and the message become its note, shown on air) or turns it down. The list is the studio's
  own and nothing is open to the internet.
- **Web remote** (Settings → Remote): a web page for a phone or computer on the station's network, laid out as the
  on-air screen — the deck with the waveform and countdowns, ▶ ❚❚ ⏭ ■ and AUTO, the clock and level meters, the
  playlist (play now / remove), the cartwalls, a library search to add a song or take a listener's **request** (♥),
  and the requests waiting (play next / turn down). In MANUAL with nothing on air, a red bar says it waits for
  PLAY, with AUTO that starts the playlist. It logs in with a station user who has the *Web remote* permission; five wrong
  passwords lock it for a minute. Plain HTTP: for the station's own network or its VPN only.
- **Station panel**: logo, station name, clock and date, countdown to the top of the hour, playlist end time,
  tracks played today, stream time (when streaming is used), the next scheduled event, and stereo peak meters.
- **Production** — a separate program, **Aertonn Production** (the station's production program; its own executable,
  `AertonnProduction` / `aertonn-production`, with its own entry in the app menu / Start menu and on the desktop):
  the **station's settings** (name, logo, crossfades, fill music, time signal, streaming, RDS texts, website, alerts),
  the **categories** (under eight fixed ones: Music, Jingles, Promos, ProgAutor, Fillers, Redação, Spots, Takes), the
  **cartwalls**, music import, and events, ad breaks, clients, hour templates and the daily playlists, for whoever
  runs the station; the on-air screen has no way into it. The on-air program's own Settings only has what belongs to
  that computer (sound cards, microphone, the database, keys). Save writes `schedule.json` and the playout picks it up within a few seconds (it keeps when each event
  last ran in `schedule-state.json`, so the two never write the same file). It places what happens at set times on
  **week calendars** (days across, times down, like a traffic system). Click a cell to put the selected item there, drag
  to fill many cells, or click a time for every day; rows can be every 5 to 60 minutes from any minute (every hour
  at :20), and exact times such as 12:59:55 can be added as rows. Other items show faintly in their cells.
  - **Events** play a file, the newest file in a folder (a news bulletin downloaded there; optionally only if it
    is recent) or another station's stream for a set time. A **series** plays another file on some days: one for each
    day of the week (a horoscope Monday to Sunday) and one for given dates (an episode on its day); a day without one
    plays the event's own file, or nothing.
  - **Ad breaks** have a **running order**, built like a small playlist: jingles and named **advert sections**
    (for example *Antes do SH*, *Depois do SH*, *Promos*). A section plays the adverts booked into it that day; a
    jingle can be set to play only when the section after it has adverts (a section opener). A break with no
    adverts at all is skipped.
  - **Clients**: each client has campaigns. A campaign has its dates, one or more audio files
    (they take turns), the **section** it goes in and its **position**: automatic, 1–5 from the start of the
    section or 6–10 at its end (10 = last). Each client can have a **sector** (Cars, Banks…): automatic adverts
    are put so the same client, or two clients of the same sector, never follow each other where that can be
    helped; none is ever left out, and the Home page says when it can't be helped. The campaigns calendar shows a real week (with week navigation): one row per break time, and in
    each cell how many adverts the campaign's section has there and how long they run (`02 | 0:45`). A click places
    the selected campaign in that break every week, or on that date only; only breaks that have its section can be
    clicked. The client's name goes on the proof of broadcast. Adverts made with earlier versions become a client
    and a campaign each. **Billing…** counts every client's spots over a month (last month by default), campaign
    by campaign: booked, on air, not on air, on air without being booked and time on air, as the certificates
    count them, to save as CSV for the accounts or print.
  - **Longest break**: an ad break can have a longest length (Ad breaks → Longest). The Home page warns when the
    adverts booked today make it longer; nothing is left out on air.
  - **Shown ahead in the playlist**, item by item (a break's jingles and each advert with its advertiser, each with
    its start time): the events and breaks coming up appear in the playlist where they will play
    (tagged SCHEDULED, with their start time and how they start: hard, can wait N minutes, or ends at its time),
    and the start times after them allow for them. They become real playlist items when they are due.
  - **Playlists** (hour templates): templates whose lines play in order — a song (or
    jingle, advert…) from a music library category, or a file from a folder — placed on the week calendar by hour.
    The daily playlists are made from them ahead of time (see **Daily playlists**).
  - **Missed while stopped**: scheduled items whose time passed more than 2 minutes ago while the player wasn't
    playing (stopped overnight, after a restart) are left out, with a line in the log, not played late one after
    the other. **Ad breaks are the exception**: one that comes due while the player is stopped or paused shows
    *PLAYER STOPPED: IT PLAYS ANYWAY* with a countdown on the break badge and goes on air 10 seconds later (Play
    starts it at once); after it the player stops again, as it was.
  - **Ad breaks stand out**: a green band behind their rows, the money sign (Settings → Station; empty = this
    computer's currency) instead of an icon on each advert, and the advertiser under it. When the next break is
    less than 10 minutes away, a **BREAK IN mm:ss** countdown shows on the deck with how it starts, red in its
    last minute.
  - Each starts in one of three ways:
    - **soft**: after the item on air ends, optionally at most N minutes late (then what is on air fades out) and
      from N minutes early: a window such as "between :48 and :55", where it takes the first song end;
    - **hard**: on the second, fading out what is on air;
    - **ends at its time** (backtimed): for a break that has to finish before the news, e.g. at 59:55. It goes into
      the playlist 15 minutes before, where it will fit best, and the songs before it are adjusted as the hour goes
      on: a song that wouldn't fit moves after the break, a gap is filled with a fill song that fits
      (Settings → Safety), and whatever is still on air when the break has to start fades out. Gaps under 15 s
      are left, so the break starts that much early.
  - Its items go into the playlist tagged with its name, and the playlist carries on after them. With the player
    stopped they wait as next. An event that fell due while the app was not running (a crash, a restart) still
    starts if it is at most 2 minutes late; older ones are logged as missed.
  - **What the host may change**: each event and break sets whether its items can be removed and moved, moved
    only, or neither (locked, the default for ad breaks). Locked items show a padlock; Remove, drag and Clear leave
    them, and starting a later item by hand keeps them in the playlist after it. A host can still press Next or
    Stop in an emergency; that is noted in the log, and the as-run log shows how long the item played.
- **As-run log and reports** (the *Reports* button): everything that goes on air, from the playlist, scheduled
  events, ad breaks and carts, is logged with its start and end time, one CSV file a day in the `as-run` folder
  next to the settings. The Reports window makes, for any days:
  - **Music played** and **music totals per song** for the collecting societies (royalties), with album, composer,
    label and ISRC from the files' tags;
  - **Adverts (proof of broadcast)**, for all advertisers or one;
  - the whole log.
  Save them as CSV (comma or semicolon separated) or as a page to print or save as PDF.
- **Loudness levelling** (Settings → Audio): every item plays at the same perceived loudness. Each file is measured
  (EBU R128) in the background when it is added to the playlist, a cart or the schedule, and remembered; loud
  songs are turned down and quiet ones up (at most 6 dB by default, never past -1 dBFS peaks). The files are not
  changed. Off by default: switching it on makes the output quieter than most modern masters, so check the desk.
- **Now playing on the website** (Settings → Website): when what is on air changes, the app posts it as JSON to an
  address you choose, with a key, and the cover picture if you want it. It also writes **files from templates**
  (`{artist}`, `{title}`, `{next_title}`, `{show}`, `{presenter}`…: a line for the website or a streaming encoder, an
  XML or HTML page) and the **cover picture** (or the station's logo when a song has none), to a file, by **FTP / FTPS**
  or by **HTTP PUT**. Every change can be **held back** by the stream's delay, so the website changes when listeners
  hear it. A **Test** button beside the page's address and on each text and the cover (also in Aertonn Production) sends that
  one once and says what the page or the FTP server answered. Songs marked **Not on the website** in the library
  (right-click) are never sent: the website keeps what it had. [docs/now-playing](docs/now-playing) has the format and a PHP page that keeps it in `nowplaying.txt` and
  `nowplaying.json`, and takes the uploaded files.
- **Listener counts** (Aertonn Production → Station settings → Streaming → *Count the listeners*): every minute the computer on
  air reads how many listen from the Icecast or Shoutcast server's public statistics (several mount points added up, also
  for a stream from another encoder) and keeps it in the database; the status bar shows the number now, and Aertonn
  Production → Station → **Listeners** shows a day hour by hour (average, most, fewest) with what played in each hour and the
  listeners when each item started. Reports has *Listeners per hour*, and the as-run log a listeners column.
- **The studios' logs in Aertonn Production** (Station → **Studios**): each studio computer (on air or standby) sends its log to the database every
  15 seconds (also its watchdog's, and Rec's and Production's on that computer; what it couldn't send while the database was
  away, once it is back), kept 14 days: a computer and a day, the problems in red (the sound stalling, the database or
  the stream lost, silence, restarts, alerts, errors), only the problems, a search, saved as a file. Home → *Needs
  attention* lists each computer with problems in the last hour.
- **Downloads** (Aertonn Production → Station → **Downloads**): files fetched again and again, such as the news bulletin an
  agency puts on its website every hour, always saved under the same name, so the playlists and events that play that
  file get the latest. From the file's own address, from a **page** with a link to it (the first link on the page
  that matches a pattern, by default the first address ending in `.mp3`, also when it is written in the page's
  script), or from an **FTP** server; a user and password if it asks for one. Every so many minutes, or at set minutes
  past each hour. The computer on air fetches them (never a standby one): into a temporary file next to its own,
  checked (it must play, and for at least so many seconds), then put in its place when it isn't on air (never under
  the player; the copy read ahead is let go, and auto cue's cue points made again); the same file again only counts as
  fresh. A failed fetch is tried again every 2 minutes, and the old file stays. Not fetched for its *too old* time
  (90 minutes by default), it is passed over on air (no yesterday's news), the log says so and an alert goes out
  (Station settings → Alerts). **Test** fetches it in Production and says what it found and how long it plays. A fetch takes
  at most 5 minutes and 200 MB (a live stream behind the link isn't a bulletin). `ftps://` is FTP with explicit TLS.
  On a Windows computer on air writing to a share, the file is put in place only when no other computer has it open
  (else tried again).
- **Music report** (Aertonn Production → Library → Music report): for the last 7, 30 or 90 days, the songs and artists played
  most (from the as-run log), each category's share of the songs played, how many hours of the daily playlists kept
  each hour template's targets (by what played in each hour that went by), and the songs of a category not played for so many days (or never).
- **Shows as podcasts** (Aertonn Rec → Settings → Podcasts): once a show has ended and the recording file holding its
  end has closed, its stretch of the recordings is saved as an MP3 in the podcast folder, a feed (`podcast.xml`, with the iTunes tags podcast apps read)
  lists the latest episodes (older ones deleted), and both can be sent to an FTP folder or a folder; which shows, how
  many kept, the bitrate, the feed's name and the address it is published at; **Make the last one now** to try it.
- **A risky setup is said**: on Wi-Fi with no network cable, on battery, or (Windows) a Wi-Fi adapter Windows may switch
  off to save power — the STUDIO lamp turns amber with what to do, the log says it, and Production's Home (and, with a shared library, its studios list) shows it.
- **Streaming**: MP3 or OGG to Icecast 2 or Shoutcast v1, with "now playing" titles sent to the server.
- **Aertonn Online** (the stream sender, a program of its own): an input of the computer (the desk's programme output,
  with the microphones) or another stream, relayed, to Icecast or Shoutcast, MP3 or Ogg Vorbis. It stays on air by
  itself: a connection that fails or drops is tried again every N seconds for as long as it takes, a backup server
  after so many failures (and back to the main one, with no gap, once it answers), a server that stops taking the
  stream counts as dropped; a silent, unplugged or dropped source is replaced by silence or a fallback file, so the
  listeners stay, and opened again by itself (an input chosen by name is never swapped for another microphone).
  Alerts (off the air, backup, no sound, silence, "still online"), the day's events kept 90 days, today's figures
  (time online and off, drops, listeners). Security: goes online when it opens and with the computer, an optional
  lock password (its hash only) to stop, change the settings or close, the servers' passwords in a settings file only
  this computer's user can read and never in the log.
  Click the STREAM button to start and stop (also while it is still connecting), or right-click it for Start / Stop;
  after an error a click retries and right-click → *Turn streaming off* clears it. It can also have a shortcut.
  One click on the **STREAM** badge next to ON AIR starts or stops it. The badge and the stream time show on a web
  radio, or on an FM station once a streaming server is set up (a source password is entered); otherwise they are
  hidden. The stream has a **clock of its own**: what the music card plays is copied to it, half a second behind, and
  sent in real time; if the card stops being fed (a network share that doesn't answer, a USB card pulled out), the
  stream goes on with silence, so the server keeps its listeners, and after so many seconds with a fallback file (a
  station ID or "we'll be right back", looped, read into memory when the stream starts: Station settings → Streaming →
  *When the sound card stops*). Once the card plays again the stream follows it; the STREAM lamp is amber meanwhile
  and the log (and Production's studios' logs) says it.
- **Playback buffer** (Settings → Audio): defaults to 50 ms. Increase it if audio breaks up under load.
  The value is local to each Broadcast computer and takes effect on restart.
- **Separate outputs for the mixing desk**: music and cartwall can each go to their own sound card or output pair
  (Out 1–2, 3–4, …), so they come up on separate desk faders. A test tone helps you find which fader is which.
  The stream always carries music and cartwall together. A third output, **Preview**, is for pre-listening in the
  cue editor and is never streamed.
- **Web radio microphone**: set the station type to *Web radio* (Settings → Station) and a **MIC** button appears.
  Hold it (or F9) to talk, or choose on the Microphone tab to press it once to open the mic and again to close it.
  Music and cartwall fade down to a set level while it is open and come back up when it closes. The mic
  goes into the stream only, not to the audio outputs, so you don't hear yourself with a delay; use headphones.
  The input, mic level, music level while talking and fade times are on the Microphone tab. With *FM radio* the
  mic goes through the mixing desk and there is no MIC button.
- **Backups** (Settings → Safety): every day at a set time (and *Back up now*), one zip with the database (MySQL:
  an SQL file that puts every table back with `mysql name < file`, made by the app, so it works on Windows too;
  SQLite: a copy) and the station's files; kept for 14 days (the newest three always).
- **Alerts** (Settings → Alerts): by Telegram, email and/or a web address (JSON POST), when there is silence on air,
  the stream is down, the engine stops responding, the app had to be started again after a crash or a freeze, the
  database is unavailable, a disk is nearly full, the computer's clock is off (checked against a time server), a
  backup fails, or — from an hour you choose, 18:00 by default, and only from the computer on air — tomorrow's daily
  playlists aren't ready (hours with no playlist, empty or short, files not found, an ad break or event that would be
  left out; a news folder that gets a fresh file each hour isn't counted); and again when it is fixed. Aertonn Production's
  Home lists the same about tomorrow. *Send a test alert* checks the setup.
- **Graphics on Linux with NVIDIA**: the app tells the driver to sleep instead of spinning a CPU core while it waits
  for the screen (`__GL_YIELD=USLEEP`, unless set already).
- **Top of the hour time signal** (Settings → Time signal): the pips (five short, the long one on the hour) or your own
  audio file, timed to end on the hour. Either play it **over** whatever is on air, or **stop** what is on air: it
  fades out just before the signal and the next playlist item starts right after it (in AUTO). Or turn it off.
  It plays on the Cartwall output and in the stream, and follows the computer's clock. **Hour announcements**: a
  folder with a file for each hour, the hour's number at the end of the name (`HRS05.mp3` at 05:00, `HRS22.mp3`
  at 22:00; midnight 00 or 24), played instead of the signal (ending on the hour) or right after it; an hour
  without a file gets the signal only.
- **Languages**: English, Português and Français built in (Settings → Station → Language, from the next start;
  automatic follows the computer). Every window and message is translated; dates and day names follow the language.
  **More languages without a new version**: Settings → Station → **Add a language…** opens the translations folder
  (`translations` in the settings folder; a `translations` folder next to the program works for every user of the
  computer). A file there named after a language (`de.json`, `es.json`, `pt-BR.json`) adds it to the list; one named
  after a built-in language (`pt.json`) corrects or completes its texts. The file maps each English text to its
  translation (`{"Add pause": "Pause hinzufügen"}`); texts left out stay in English. The built-in translations are in
  `src/Playout.App/i18n/`: `python3 scripts/i18n-check.py` lists texts that have no translation (`--file de.json`
  checks one file), and `--template de > de.json` writes a starting file with every text.
- **Crossfade**: song to song as set in Settings → Audio; into or out of a jingle, promo, advert or programme its
  own value, 0 by default (the song ends, the jingle starts clean and plays to its end).
- **Settings** (Ctrl/Cmd+,): station name, logo, genre, website and station type, crossfade length, audio outputs,
  loudness levelling, microphone, time signal, safety, library, keyboard shortcuts, the streaming server, RDS and
  the website.
- **Updates**: checks GitHub Releases at start and every 6 hours (can be turned off in Settings → About, which also
  has *Check now*). A new version shows a green *Update available* button; nothing is installed until you click
  it. Installed with the Windows setup or the .deb or .rpm package, it downloads the package, checks its SHA-256 and
  installs it (Windows: the app closes and restarts on the new version; Linux: asks for the admin password, then
  offers a restart). Portable zip/tar copies open the download page instead.
- **RDS** (Settings → RDS): the radio text shows artist and title of the song on air (your own template, up to 64
  characters) and the station's text during jingles, adverts and when stopped; `{show}` and `{presenter}` put in the
  live show on air (empty when none is); the PS is fixed. It is sent when
  the item changes and again every minute, so a restarted encoder catches up. Encoders are reached by TCP, UDP or
  a serial port, with **ASCII commands** (`RT=` / `PS=` by default, editable: PIRA32, P232, MRDS, DEVA and most
  others) or **UECP**; or the text is written to a file. *Send now* tests the connection. It can also send
  **RT+** tags (where the title and the artist are in the radio text): with an editable command over
  ASCII, or over UECP as the RT+ application (ODA, AID 4BD7) in group 11A or another, announced in type 3A groups.
- Remembers the playlist, carts and settings between runs.
- **Never off air** (Settings → Safety):
  - **Silence detection**: if nothing is heard for a set time (default 15 s under -45 dB) while an item plays, AUTO
    and ASSISTED skip to the next queued item and a red SILENCE warning shows. After three silent items in a row it stops skipping
    and only warns, because the fault is then the sound card or the output rather than the files.
  - **Fill music**: when the playlist runs out in AUTO, songs are added from chosen library categories (not the
    same song within 3 hours or the same artist within an hour, the longest-rested first, using every studio's
    play history), or from a folder. With the library, the folder is the backup while the library can't be
    reached.
  - **Crash-safe**: settings and the playlist are saved every few seconds, written so that a power cut can't corrupt
    them (with a backup copy). After a crash, power cut or restart the app carries on with the item after the one
    that was on air, and turns streaming back on.
  - **Watchdog**: the app runs under a small supervisor process that starts it again if it crashes or its audio
    engine stops responding. If the audio device fails to open at startup, Broadcast stays open and offers
    **Audio settings** so you can select a working output and reopen it. Run with `--no-watchdog` to turn off
    the supervisor for one run.
  - **Start at login** (Windows, Linux, macOS). For an unattended studio computer, also turn on automatic login
    and turn off sleep.
  - **Stream reconnect**: a lost or refused connection to the streaming server is retried (5 s, 10 s, … up to every
    60 s) until you switch streaming off.
  - **Log**: what went on air, warnings, errors and restarts, one file a day in the `logs` folder next to the
    settings, kept for 90 days.

### Keyboard shortcuts

Play, Pause, Next, Stop, the mic, streaming on/off and each of the 12 carts can be given any key or combination in
**Settings → Shortcuts** (click a box, press the key). Cart keys play or stop the carts of the cartwall on screen,
and each cart shows its key in its corner. Plain keys don't fire while you type in a text box. The defaults:

| Key | Action |
| --- | --- |
| F5 / F6 / F7 / F8 | Play / Pause / Next / Stop |
| F9 (hold) | Microphone open, music ducked (web radio) |
| (none) | Stream on/off, carts 1–12 |

These are fixed:

| Key | Action |
| --- | --- |
| Ctrl/Cmd + O | Add files |
| Ctrl/Cmd + S | Save playlist |
| Ctrl/Cmd + E | Edit cue points of the selected item |
| Ctrl/Cmd + T | Edit tags of the selected item |
| Ctrl/Cmd + ↑ / ↓ | Move selected playlist items |
| Ctrl/Cmd + , | Settings |
| Delete | Remove selected items |
| Enter | Put the selected item on air |

### Item types

The type icon in the playlist comes from the folders a file is in:

| Folder name contains | Type |
| --- | --- |
| `jingles`, `ids`, `sweepers`, `stingers`, `vinhetas` | Jingle |
| `ads`, `spots`, `commercials`, `comerciais`, `publicidade` | Commercial |
| anything else | Music |

So `Music/Jingles/Station ID.mp3` is a jingle. This is a first version, and category rules in the music library
will replace it later. Items put in the playlist by the schedule have their own types wherever the files are:
adverts are commercials, the jingles in a break's running order are jingles, and what events play (news,
shows) is a **programme**, which RDS, the website and the music reports don't treat as a song.

### Cue points

Right-click a playlist item (or a file in the music browser) and choose **Edit cue points…**, or press Ctrl/Cmd+E.

| Marker | What it does |
| --- | --- |
| **Cue In** | Playback starts here, which skips silence or a count-in. |
| **Intro** | End of the intro. While it runs, a green **INTRO** countdown shows how long you can talk. |
| **Outro** | Start of the ending. From here a purple **OUTRO** countdown runs to Cue Out. |
| **Mix** | The next item starts here, and this one keeps playing unfaded until its Cue Out. Use it for songs that end on a hit or a long tail. With no Mix marker, the normal crossfade (Settings → Audio) applies. |
| **Cue Out** | Playback stops here, which cuts silence or a long fade at the end. In MANUAL mode the deck stops here. |

In the editor, pre-listen on the **Preview** output (Settings → Audio). Click the waveform to jump, and use Space to
play or pause and ←/→ to move 1 s (hold Shift for 0.1 s). The mouse wheel zooms. **Set** puts a marker at the
playhead, ▶ plays from 3 s before it, and you can also type times such as `1:23.4`. **Auto-detect** sets Cue In
and Cue Out at the first and last sound, and Mix where a fade-out has died down.

Cue points are saved per file in the music library (your audio files are never modified), so studios sharing a
library share them: an edit in one studio reaches the others within half a minute. A file from outside the music
folders is added to the library for this. Each computer also keeps its own copy in `cues.json` next to the
settings, which is used while the library can't be reached. Cue points apply wherever the file is used, and
changes to the item on air take effect straight away.

**Auto cue** (Aertonn Production → Station settings → Audio, off by default): the computer on air gives the songs coming
up that have no cue points theirs from their sound, one at a time in the background (from the waveform it reads
anyway): Cue In past silence at the start (up to 10 s), Cue Out before silence at the end, and Mix where a fade-out
has gone quiet (on a hard ending none: the crossfade, from the new Cue Out). They are kept in the library like the
rest, marked as auto cue's (`cues_auto`, with the file's size: another file under the same name, such as a news
bulletin fetched again, has them made again; schema 30), so every studio has them and the daily playlists
made after count them. Only the computer on air looks at the songs (a standby one has them from the library).
Cue points set by hand are never touched (auto cue never writes over them, also in the library), and editing auto
cue's makes them set by hand. With it off, auto cue's cue points are left out (in the studios and in Production). A file
whose cue points are all cleared gets auto cue's again; to keep a song as it is, type 0:00 as its Cue In in the cue
editor.

> Give Preview its own output, such as the desk's PFL/cue input or a headphone card. If it shares an output with
> Music or Cartwall, the editor warns you that what you play will be heard on air.

## Building

### 1. Install the .NET 10 SDK

| OS | How |
| --- | --- |
| Windows | `winget install Microsoft.DotNet.SDK.10`, or the installer from <https://dotnet.microsoft.com/download> |
| macOS | `brew install --cask dotnet-sdk`, or the installer from <https://dotnet.microsoft.com/download> |
| Linux | Your distribution's `dotnet-sdk-10.0` package, or the install script:<br>`curl -sSL https://dot.net/v1/dotnet-install.sh \| bash -s -- --channel 10.0`<br>then `export PATH=$HOME/.dotnet:$PATH DOTNET_ROOT=$HOME/.dotnet` |

Check it with `dotnet --version` (it should print 10.x).

### 2. Download the BASS libraries

BASS isn't committed to the repository. Fetch it from un4seen.com with the script for your OS:

```bash
# macOS / Linux (fetches the libraries for the OS you're on)
./scripts/fetch-bass.sh

# Windows (PowerShell)
.\scripts\fetch-bass.ps1
```

They are saved to `native/linux-x64`, `native/osx` or `native/win-x64`. To build for another OS as well,
pass the platform: `./scripts/fetch-bass.sh win`, or `all` for all three. PowerShell uses
`-Platform win|osx|linux|all`.

### 3. Run it

```bash
dotnet run --project src/Playout.App
```

To try it without sound (BASS's "no sound" device), run `dotnet run --project src/Playout.App -- --device=0`.
This sends every output to that device and ignores the routing in Settings.

### 4. Make a release build

`./build.sh` builds ready-to-ship packages for Windows and Linux (and, on a Mac, macOS) in `dist/` and fetches any missing BASS libraries
first: a `.zip` and a `-setup.exe` installer for Windows, and a `.tar.gz`, a `.deb` (Debian, Ubuntu, Mint…) and an
`.rpm` (Fedora, RHEL, Rocky, AlmaLinux, openSUSE…) for Linux. The installer needs NSIS (`sudo apt install nsis`) and
the `.rpm` needs rpmbuild (`sudo apt install rpm`); without them the script skips that step. Install the `.rpm` with
`sudo dnf install ./aertonn-1.0.0-1.x86_64.rpm` (or `zypper install`).

Use `./build.sh win` or `./build.sh linux` for one platform, `./build.sh win-zip` for the Windows portable ZIP alone, and
`./build.sh all 1.0.0` to set the version (by default it comes from `git describe`).

To publish a GitHub Release, commit and push your changes, then run `./release.sh 1.0.0`. It builds all five packages,
tags the commit `v1.0.0` and uploads them to the repository's Releases page. It needs the
[GitHub CLI](https://cli.github.com/) (`sudo apt install gh`, then `gh auth login`). First it runs
`scripts/check.sh` — everything builds with no warnings, every text is translated, and the headless checks in
`tests/Sintoniza.Checks` pass (the on-air engine, the on-air program and Aertonn Production, with no sound and settings of
their own) — and after building it opens the Windows and Linux packages to check that the programs in them can start.
Nothing is published if any of it fails. `scripts/check.sh` can be run on its own at any time (about a minute).

#### macOS

`./build.sh mac 1.0.0` builds, for Apple Silicon (`arm64`) and Intel (`x64`) Macs, **Aertonn Broadcast.app**,
**Aertonn Production.app**, **Aertonn Rec.app**, **Aertonn Tempo.app**, **Aertonn Online.app** and **Aertonn Import.app** (which start the
first's production, recorder, clock or stream sender program, or it as the import program; keep them in the same folder, normally Applications), with their icons and the
microphone permission text. When upgrading from Sintoniza, open each renamed app you use once to refresh its login item.
You can then remove the older Sintoniza bundles.

- **On a Mac** (best): they are signed and put in `dist/Aertonn-1.0.0-macos-arm64.dmg` and `-x64.dmg`, a disk image
  with a link to Applications to drag them onto. To add them to a release made with `./release.sh` on Linux: on the
  Mac, `git pull`, then `./release-mac.sh 1.0.0` (needs `brew install gh` and `gh auth login`).
- **On Linux**: they go in `.zip` files. An Apple Silicon Mac only starts signed apps, so these are signed ad hoc if
  [`rcodesign`](https://github.com/indygreg/apple-platform-rs) is installed; otherwise sign them once on the Mac after
  copying them to Applications: `codesign --force --deep --sign - "/Applications/Aertonn Broadcast.app" "/Applications/Aertonn Production.app" "/Applications/Aertonn Rec.app" "/Applications/Aertonn Tempo.app" "/Applications/Aertonn Online.app" "/Applications/Aertonn Import.app"`.

**Signed so macOS opens them without a warning (no "Move to Trash").** macOS only trusts apps downloaded from the
internet when they are signed with an Apple **Developer ID** and **notarized** by Apple; nothing else avoids the
warning. Once:

1. Join the [Apple Developer Program](https://developer.apple.com/programs/) (paid, yearly).
2. In Xcode → Settings → Accounts → Manage Certificates (or on developer.apple.com), create a **Developer ID
   Application** certificate; it goes in the Mac's keychain. `security find-identity -v -p codesigning` shows its
   full name, e.g. `Developer ID Application: César Araújo (AB12CD34EF)`.
3. Make an app-specific password at [account.apple.com](https://account.apple.com) and keep it for notarization:
   `xcrun notarytool store-credentials sintoniza --apple-id <your Apple ID> --team-id AB12CD34EF --password <that password>`

Then each release, on the Mac, as before: `./release-mac.sh 1.2.2` (or `./build.sh mac 1.2.2`). It finds the
Developer ID certificate in the keychain and the `sintoniza` notary profile by itself and says so
(`▶ macOS signing: Developer ID Application: …; notarized: sintoniza`); with several certificates, or another
profile name, set `MAC_SIGN_IDENTITY="Developer ID Application: …"` and `MAC_NOTARY_PROFILE=…`.

Every file of the apps is signed with the hardened runtime, the disk images are signed, sent to Apple, and the ticket
is stapled to them (a few minutes each): they open straight away, on any Mac.

**Without a Developer ID** the apps are signed *ad hoc*, and the first time macOS says it can't check them — on recent
macOS with **Done** and **Move to Trash**. Press **Done** (not Move to Trash), then System Settings → Privacy &
Security → **Open Anyway** (once for each app); or, in Terminal, once after copying them to Applications:
`xattr -dr com.apple.quarantine /Applications/Aertonn*.app`. `scripts/make-icns.py` remakes the icons.

To publish by hand instead, build a self-contained release, which needs no .NET installed on the target machine:

```bash
# Windows (64-bit)
dotnet publish src/Playout.App -c Release -r win-x64 --self-contained -o dist/win-x64

# macOS: Apple Silicon and Intel
dotnet publish src/Playout.App -c Release -r osx-arm64 --self-contained -o dist/osx-arm64
dotnet publish src/Playout.App -c Release -r osx-x64   --self-contained -o dist/osx-x64

# Linux (64-bit)
dotnet publish src/Playout.App -c Release -r linux-x64 --self-contained -o dist/linux-x64
```

You can publish for any OS from any OS, provided you have fetched that platform's BASS libraries (step 2).
The build copies the matching libraries into the output folder automatically.

Then start the app:

- **Windows:** `dist\win-x64\AertonnBroadcast.exe`
- **macOS:** `dist/osx-arm64/AertonnBroadcast` (for an app to install, use `./build.sh mac`, above). The build is
  unsigned, so if macOS blocks it, run `xattr -dr com.apple.quarantine dist/osx-arm64` once.
- **Linux:** `dist/linux-x64/AertonnBroadcast`. Audio goes through ALSA, which works with PulseAudio and PipeWire.

The Windows ZIP also includes `AertonnProduction.exe`, `AertonnRec.exe`, `AertonnTempo.exe`,
`AertonnOnline.exe`, and the `AertonnImport.exe` command-line scanner. For the graphical Import app, open
**Open Aertonn Import.cmd** from the extracted ZIP or use the **Aertonn Import** shortcut created by the installer.
Both launch `AertonnBroadcast.exe --import`. Run `AertonnImport.exe --help` in a terminal for the scanner.

## Using it

**The user manual (PDF, with screenshots):** [English](docs/manual/Aertonn-Manual.pdf) ·
[Português](docs/manual/Aertonn-Manual-PT.pdf) — each
program step by step: first setup, the on-air screen, Aertonn Production with the daily playlists, Aertonn Import,
everyday tasks and what to do when something isn't right. The same in text: [docs/user-guide.md](docs/user-guide.md).

It is installed with the program: Settings → About → **User manual** opens it in the program's language; Windows has
it in the Start menu, the macOS disk image next to the apps, and Linux in `/usr/share/doc/radio-playout` with a
"Aertonn Manual" entry in the app menu.

To make the manuals again after a change (a demo station is built in `/tmp/sintoniza`, every window photographed
headless, then printed to PDF; needs ffmpeg, python3 with Pillow and Chromium): `docs/manual/make-manual.sh` (both),
or `docs/manual/make-manual.sh en` / `pt`.

## Project layout

```
src/Playout.Engine   Audio engine: BASS, main mixer, playlist automation, carts, streaming, waveforms.
                     Runs on its own thread; the UI only calls its public API.
src/Playout.Library  The database (SQLite / MySQL): music library, schema, backups, and the folder scanner.
src/Playout.App      Avalonia desktop UI: every window of Aertonn Broadcast, Production, Rec, Tempo, Online and Import.
src/Aertonn.Production    Starts Playout.App as Aertonn Production (AertonnProduction).
src/Aertonn.Rec    Starts Playout.App as Aertonn Rec (AertonnRec).
src/Aertonn.Tempo  Starts Playout.App as Aertonn Tempo, the studio clock (AertonnTempo).
src/Aertonn.Online Starts Playout.App as Aertonn Online, the stream sender (AertonnOnline).
src/Aertonn.Import aertonn-import: command-line library scanner.
scripts/             fetch-bass.sh / fetch-bass.ps1: download the BASS native libraries.
native/<platform>/   BASS libraries (downloaded, not committed).
```

The engine never depends on the UI. Automation (auto-advance, crossfades) runs from BASS sync callbacks on the
engine thread, so a frozen window can't cause dead air.

Settings are stored in `settings.json` in the per-user app data folder. It is `%APPDATA%\Aertonn` on Windows,
`~/.config/Aertonn` on Linux (or `$XDG_CONFIG_HOME/Aertonn` when set), and `~/Library/Application Support/Aertonn`
on macOS. Database backups default to the `backups` subfolder. On first startup, Aertonn copies an existing
`RadioPlayout` profile if its own data folder has yet to be created. The default SQLite library is copied using
SQLite's online backup. Custom database and backup paths are respected.
The same folder has the schedule (`schedule.json`), the as-run log (`as-run`), the logs (`logs`), cue points
(`cues.json`) and measured loudness (`loudness.txt`).

## Roadmap

- News and network programmes fetched by FTP/HTTP before air time, checked to be new, with a fallback

## Support

You can support the original Sintoniza project at
[buymeacoffee.com/sintoniza](https://buymeacoffee.com/sintoniza) — also from the programs: Aertonn Broadcast's Settings →
About, Aertonn Production's Help menu and the ☕ button in Aertonn Rec.

## Licensing

- **BASS** is free for non-commercial use. Commercial use, including running it at a commercial station or
  selling the software, needs a licence from [un4seen](https://www.un4seen.com/).
- **Avalonia** and **ManagedBass** are MIT licensed.
- **TagLib#** (tag editing, library scanning) is LGPL 2.1.
- **Sangeun Kum's Singing Voice Detection model** (automatic vocal intro cues) and **ONNX Runtime** are MIT licensed.
- **Microsoft.Data.Sqlite**, **MySqlConnector** and **System.IO.Ports** (RDS on a serial port) are MIT licensed,
  **Dapper** is Apache 2.0, and SQLite itself is public domain.
- The licence for this project's own code hasn't been chosen yet.

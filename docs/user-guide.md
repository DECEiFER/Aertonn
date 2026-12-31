# User guide

Aertonn is six programs and a command, sharing one database (the **library**: music, categories, the schedule,
the daily playlists and the play history):

| Program | Who uses it | What for |
| --- | --- | --- |
| [**Aertonn Broadcast**](#1-aertonn-broadcast-on-air) | the host, in the studio | what goes on air: the playlist, cartwall, microphone, streaming |
| [**Aertonn Production**](#2-aertonn-pro) | programming, the commercial department, whoever runs the station | the station's settings, categories and cartwalls; events, ad breaks, clients and campaigns, hour templates, and the **daily playlists** song by song |
| [**Aertonn Import**](#3-aertonn-import) | whoever looks after the music | bringing folders of music into the library, in categories |
| [**Aertonn Rec**](#4-aertonn-rec) | the technician, the station's management | records what the station broadcasts and keeps it (the law asks for 30 days); exports a stretch for the regulator, a client or a complaint |
| [**Aertonn Tempo**](#5-aertonn-tempo) | the host, in the studio | the studio clock on a screen: the seconds in a ring of lights, the date, the ON AIR sign |
| [**Aertonn Online**](#6-aertonn-online) | the technician | sends the station's sound to the streaming server (Icecast, Shoutcast) and keeps it there |
| [**aertonn-import**](#7-aertonn-import-command-line) | the technician | the same scan from the command line, e.g. every night |

Each has its own entry in the app menu (Linux), the Start menu and desktop (Windows) or Applications (macOS). Only one
copy of each runs on a computer. With a MySQL / MariaDB library, Production and Import can run on other computers (the
commercial department, a music office): the studio sees their changes within seconds.

Broadcast **Settings** covers the computer's sound cards, microphone, shortcuts, and display. Set station-wide
options in **Aertonn Production**. The database connection is configured in Production on each computer.

The screens follow the language chosen in the on-air program's Settings → General (English, Português, Français).

**Users.** By default, Aertonn asks for a **user and password** — the on-air program, Production, Import, the on-air program's
Settings and the web remote — the station's users, the same in every studio (see
[Users and permissions](#users-and-permissions)). A new library has two: **admin** / **admin** (may do everything)
and **dj** / **dj** (a presenter: on air, voice tracks and the web remote). Change those passwords first (Production →
Station → Users); until then Production's Home reminds you.

---

## First setup

On each studio computer:

1. In Production, open **Library → Database connection**. Choose SQLite for a file on this computer, or
   MySQL / MariaDB for a server several studios share. Click **Test** and restart the Aertonn apps after saving.
2. In Broadcast **Settings → Audio**, choose the sound card and channel pair for **Music**, **Cartwall** and **Preview**. Test plays a short tone on
   each. Use headphones or the desk's PFL/cue for Preview.
3. **Safety** → *Carry on playing when the app starts, if it is in AUTO*, *Start the app again if it crashes*, *Start
   the app when I log in*, and the daily backups.

Then once, for the whole station, in [**Aertonn Production**](#2-aertonn-pro) (log in as **admin** / **admin**):

4. **Station settings** → name, logo, *FM* (mic through the desk) or *Web radio* (mic through the computer),
   crossfades, silence detection and **fill music** (what plays if the playlist ever runs out), time signal,
   streaming, RDS texts, website, alerts.
5. Put the music in categories with **Import music** (or [Aertonn Import](#3-aertonn-import)), make the
   **Cartwalls**, then build the hour templates and ad breaks.
6. Back in the on-air program: switch to **AUTO** and press **Play**. From then on the playout plays the daily
   playlists, the ad breaks and events at their times, and keeps each hour on time.

The first studio started after updating to this version publishes its own settings as the station's; from then on
they are changed in Production only.

---

## 1. Aertonn Broadcast (on air)

Double-click the waveform of the track on air to jump to the point under the cursor, between Cue In and Cue Out.
Enable **Blend deck waveforms during track mixes** in **Settings → Screen** to preview the next queued file
as it approaches the Mix point. Reordering or removing files updates the preview, and the waveforms keep
moving through the handoff.

Broadcast and Production each remember their window size and whether they were maximized when closed.

After signing in to Broadcast, use **Sign-in preferences…** beside **Log out** to choose a default DJ and
optionally enable automatic sign-in on this computer. Automatic sign-in requires that DJ's password and
permission to work on air at this station. Closing the window keeps your preference. **Log out** locks the session
and turns automatic sign-in off. You can also clear the checkbox in **Sign-in preferences…**.

### The screen

- **Top left — the deck.** What is on air, with its waveform, **ELAPSED** / **REMAINING**, the **INTRO** countdown
  (talk over the intro), **OUTRO** and **MIX** points, and **NEXT**. The badge shows *ON AIR*, *STOPPED*, *SILENCE*
  (nothing heard although something plays) or *BREAK IN mm:ss* before an ad break.
- **Transport:** **Play** (F5), **Pause** (F6), **Next** (F7: crossfades to the next item now), **Stop** (F8).
  The mode button cycles through **AUTO**, **ASSISTED** and **MANUAL**. Assisted advances the queue and honours
  pauses. Auto also loads rotations. Manual waits for you to start each item. In Manual,
  each song in the playlist has a green **▶** that puts it on air at once, and the song on air an orange **fade-out**
  button: it fades out over 3 seconds, and the next item waits for you.
- **Notes for the presenter** (from the daily playlists, Production): under **NEXT**, the note of the item on air and of the
  next one — what to announce, the sponsor to mention; an hour's note comes with its first item.
- **Top right — the station.** Clock, *TOP OF HOUR* countdown, *PLAYLIST ENDS*, *PLAYED TODAY*, **NEXT EVENT** — the
  next thing with a fixed time (an event, an ad break, a timed item), with a large countdown that turns amber in the
  last minute and red in the last 10 seconds — stream time, and the level meters. **STREAM** starts and stops the internet stream (server: Production → Station settings → Streaming).
- **Bottom left — the playlist.** **Bottom right — Cartwall / Library / Folders** tabs.
- **The ON AIR sign** (in the station panel, above the meters). It lights red with **MIC LIVE** while the microphone
  is open (the MIC button, or the desk's mic fader by GPIO), **ON AIR · show** during a live show (once its presenter has said they are there) and **ON AIR · LIVE
  INPUT** while an input of the computer is on air. It sits in space that is otherwise empty, so nothing on the screen
  moves when it lights.
- **Status line** (bottom): **Settings**, **Reports**, **Log out**, the **status lamps** and the last thing that
  happened (also in the log, Settings → Safety → Open log folder). The lamps are **STUDIO** (this computer on air, and
  the standby ones; amber, named on the lamp, when its setup is risky: on Wi-Fi with no cable, on battery, a Wi-Fi
  adapter Windows may switch off to save power — point at it for what to do), **STREAM**, **RDS**, **WEBSITE**, **REC** (Aertonn Rec on this computer: green recording, amber
  recording silence, red open but not recording, grey not running), **LIBRARY**, **TODAY'S PLAYLIST** (red when an hour
  coming up has an hour template but no daily playlist), **DEAD AIR**, **MIC**, **GPIO** and **ALERTS** (red while a
  problem is going on). Green working, amber a warning, red a problem, grey off; point at one for the whole story,
  click it for its settings.
- **Settings → Screen** chooses which lamps show, can put them in a panel under the deck with what each is doing,
  switches the ON AIR sign off, and turns on **big counters** (the time remaining, the cue points, the next event and
  the top of the hour in big digits, to read across the studio).

### Logging in

The program opens **locked**: the on-air screen shows behind the log-in, but nothing can be clicked and the keys do
nothing until a user with the *On air* permission logs in (e.g. **dj**). Locked or not, the station stays on air:
when the program starts in **AUTO** it plays straight away (Settings → Safety → *Carry on playing when the app
starts*), the schedule and the ad breaks run, and the web remote works. **Log out (name)** at the bottom locks it
again, e.g. between shows. While locked, the window can't be closed (shutting the computer down or an update still
closes it). If the library can't be reached there are no users to check: the program opens without a log-in, so the
station can still be run, and says so on the status line.

### The playlist

- Each row: number, type icon (♫ song, ✦ jingle, € advert, 🎙 program, stream), title and artist, **START**
  (expected start time) and **LENGTH**. Non-songs have their own background (colours in Production → Station settings → Playlist). The
  item on air fills with red as it plays; a line marks where each hour starts.
- **This hour** (on by default): the hour before, this hour and the first 30 minutes of the next (Settings →
  Playlist). Off: everything still to play. What played before the previous hour is never shown (it is in Reports).
- A planned song that would start after its hour has ended shows **WON'T PLAY**: in the last minutes of the hour
  the playout leaves it out, so the next hour starts on time (the song on air always plays to its end; adverts,
  breaks and locked items are never left out).
- The item on air stays at the top. If you scroll away, **On air** lights up: click it to jump back.
- Songs come from the **Library** tab on the right (double-click). **Stream…** another station's stream, or an
  **input of this computer, live** (the desk's line, a satellite receiver, a remote studio: it goes on air as it comes
  in, for a set time or until Next),
  **Open… / Save…** M3U playlists, **▲ ▼** move, **Remove**, **Clear** (keeps the item on air and what the schedule
  locked). Ctrl/Cmd+O still adds files from anywhere.
- **Double-click** (or Enter) an item to put it on air now. **Drag** rows to reorder, or drop files from the
  library, the folders tab or your file manager. Files queue at the drop indicator by default.
  Enable **Offer to import unknown files dropped on the playlist** in **Settings → Playlist** to import new files and choose their categories. Existing library files queue immediately.
- Right-click an item: *Edit cue points…* (Ctrl/Cmd+E), *Segue with the next…* (Ctrl/Cmd+G), *Edit tags…*
  (Ctrl/Cmd+T), *Remove* (Delete).
- **Segue editor:** the end of one song above the start of the next, joined where the next starts. Drag either song
  (or nudge the first one's **Mix** and **Cue Out** and the next one's **Cue In**) and **Play the join** — exactly as
  on air, on the Preview output. Moving the Mix makes a Mix marker (the first song then plays on at full level to its
  Cue Out); *Automatic* goes back to the usual crossfade. Saved as the songs' cue points, for every studio.
- Rows tagged **SCHEDULED** are ad breaks and events coming up (from Aertonn Production), shown where they will play.
- **Adverts are protected:** while one is on air, Next, Pause, Stop and putting another item on air ask first, and
  only a click on the button in the question does it.

Where the songs come from: the **daily playlists** made in Aertonn Production. The playout puts each hour in the
playlist about half an hour before it plays, and near the end of every hour it keeps time: when the next hour would
start late it leaves out an *optional* item, when it would start early it adds songs from the hour's template. What
it does is written back to the plan, so Aertonn Production shows what really plays. You can still change the playlist
on air; the plan isn't changed by that, and the as-run log has what really played.

### Cartwall

- Click a cart to play it; click again to stop. Carts play over the music on the Cartwall output. Each cart shows how
  long it lasts, and while it plays the time left.
- Several cartwalls: choose one in the list next to the tab. Keys for carts: Settings → Shortcuts.
- Drop one audio file on a tile to assign it. Right-click a tile to choose or clear its file. Broadcast and Production push
  saved assignments to each other. Production → **Cartwalls** manages wall names, colours and icons.

### Library tab (Ctrl/Cmd+F)

Open the category picker and type to filter its list. Use the arrow keys and Enter to choose a category. The
list keeps its width while you scroll or search. The file import dialog uses the same primary category picker.

Drop new files with no category selected to open import choices. Select a category before dropping files to
import directly into it after confirmation. A track in another category can be added to the selected one without
losing its existing memberships. A duplicate in the selected category shows a notification.

- Search every song as you type (artist, title, album, file name; case and accents ignored). Filter by category
  (a category includes the ones under it).
- **Double-click** or Enter: the song goes to the end of the playlist and is selected there. Right-click: *Add to
  playlist*, *Play next*, *Category*, *Also in* (a song can be in several categories), *Tempo*, *Energy*, *Voice*,
  *Language…*, *Never pick automatically*, *Edit tags…*, *Edit cue points…*, *Auto cue points…*.
- **Category…** and **Also in…** open a searchable list for the selected songs. Search using a category name or
  words from its full path. Choose **No category** to clear the primary category.
- **Edit tags…** with several songs selected: only the boxes you change are written in each (an album, a genre, a
  year, a cover for all of them); the rest, and each song's title and track number, stay its own.
- **Auto cue points…** of the selected songs: Cue In past the silence at the start, Cue Out before the silence at the
  end, and Mix where a fade-out has gone quiet. Existing cues are kept unless you check **Overwrite existing cue
  points**. In Production **Station settings → Audio**, turn off **Detect Intro 1 during Auto-Cue** to skip vocal
  analysis on imports and in both the batch and cue editors. Batch overwrite preserves the existing Intro markers
  when detection is off. Cues saved from the batch window are available to every studio.
- **✎** next to the filter: the categories editor. **Scan**: bring the library up to date now.

### Folders tab

Browse the music folders on disk; drag files or folders to the playlist. Right-click a folder → *Category* puts all
its songs in a category (and new songs put there later).

### Cue points (Edit cue points…)

Set **Cue In** (where it starts), **Intro** (end of the intro), **Outro**, **Mix** (where the next item starts) and
**Cue Out** on the waveform. *Auto-detect* finds the first and last sound and a good Mix point. Space plays and
pauses on the Preview output; ← → move by a second (Shift: 0.1 s); the mouse wheel zooms.

Use **Ending type** at the bottom of the cue list to mark a track **Fade (F)** or **Cold (C)**. Select
**Automatic** to use the audio detector again. Broadcast shows the label when **Settings → Playlist →
Playlist columns → Ending type** is on. The override is shared through the library and has no effect on cue
points or playback.

Select **Also write cue points to file tags** when saving to carry markers with the audio. The file write is optional.
Bulk imports have **Import cue points from file tags** enabled by default, and a single-file import asks when it finds
Aertonn markers. An import keeps cues already saved in the library. Cue tags use Aertonn's own field in supported
MP3, WAV, FLAC, Ogg and MP4/M4A files.

For a bulletin or replay that gets replaced at the same path, set its library **Type** to **Variable-duration
file**. With **Auto cue: use generated cue points on air** enabled, Broadcast checks the current file and uses
the station's Auto-Cue settings for that play. It keeps those markers out of the library, and cue editing is
disabled for this type. If analysis is still pending two seconds after the item is due, it starts from the
beginning. The station's normal rules for crossfades and playing out at the end of the queue still apply.

### Voice tracks in the Broadcast playlist

Right-click the first of two editable upcoming audio rows to **Insert voice track** from a file or **Record voice track**
through the separate Preview output. A single library item with type **Voice track** can also be dropped between them.
Right-click a linked voice track to replace it. Open the preceding item's segue editor to adjust how far the voice
track starts over its ending. Opening the voice track's own segue adjusts the transition into the following item.

### Web remote

Settings → **Remote**: switch it on (the port is 8090 by default) and open the address it shows on a phone or
computer on the station's network. Log in with a station user who has the *Web remote* permission (e.g. **dj**; the
phone remembers the user name). The page is laid out as the on-air screen (on a phone, one panel under the other):
the deck with the waveform, time played and left, the talk-over and ad break countdowns, **▶ ❚❚ ⏭ ■** and **AUTO**;
the station panel with the clock, top of hour, playlist end, next event and the level meters; the playlist with its
colours and tags (tap an item for *▶ Now* and ✕); and **CARTWALL** (any of the cartwalls) / **LIBRARY** (search, add
a song after the item on air). In MANUAL with nothing on air, a red bar says the station waits for PLAY, with an
**AUTO** button that also starts the playlist. An advert on air is only
cut after a question. Five wrong passwords lock it for a minute. It is plain HTTP: for the station's own network, or
from outside only through the station's VPN — never open the port on the router.

### Microphone (web radio)

With *Web radio* chosen (Production → Station settings), **MIC** (F9) opens the microphone: music and carts fade down while it
is open. Hold to talk, or press on / press off (Settings → Microphone). With *FM radio* the mic goes through the desk.

### Reports

**Reports** (bottom left): *Music played (royalties)*, *Music totals per song*, *Adverts (proof of broadcast)* (per
advertiser), *Everything (as-run log)* (with a *Listeners* column once listeners are counted) and *Listeners per hour*, for a range of days. Save as CSV (commas or semicolons) or as a page to
print / save as PDF.

### Settings at a glance

This computer's only (the station's are in Production → Station settings). Settings asks for a user with *This computer's
settings* (once logged in it stays open for 5 minutes); while the library can't be reached it opens without asking, so
the database can be fixed.

| Tab | |
| --- | --- |
| General | the language of the screens |
| Audio | outputs for Music / Cartwall / Preview |
| Microphone | (web radio) input, levels, how far the music goes down |
| Safety | start-up and crash behaviour, **several computers on air** (standby taking over by itself), log folder, **Backups** (the `backups` subfolder of Aertonn's app data folder by default) |
| Library | the database, automatic scans, **this computer's paths** (shared music under another path — see below) |
| Shortcuts | keys for transport, MIC, stream and carts |
| RDS | whether this computer sends to the RDS encoder, and how it reaches it |
| Playlist | how much of the next hour to show and whether file drops offer to import new files |
| Screen | the status lamps (a panel or small lights, which ones), big counters, the ON AIR sign, waveform blends |
| GPIO | the desk's faders and lights, by a serial port, the network or MIDI: what each input does (fader start, Next, Stop, a cart) and what each output shows (on air, an advert, a live input, silence, the ON AIR sign for a studio lamp); an input can be the mic fader (MIC LIVE) — see below |
| Remote | the web remote: on/off, port, its address (it logs in with the station's users) |
| About | version, updates, the manual |

**Production → Station settings → Audio** has the Program processor for Broadcast's software stream mix. It can
apply automatic gain control, compression, equalization, and a −1 dBFS sample-peak limiter independently. The
processor starts bypassed. The software mix includes the decks, carts, and Broadcast microphone.

On Windows x64, **Broadcast → Settings → Audio → Third-party Program DSP plug-ins** shows the local plug-ins
folder. Put a compatible x64 `bass_vst.dll` and your x64 VST2 effects there. Select the effects to enable and
restart Broadcast. They run in filename order, before the built-in processor.

### Shared music on Windows, Mac and Linux (this computer's paths)

With a shared MySQL library the songs are kept with their full path, as the computer that scanned them sees it —
`/mnt/radio/Pop/song.mp3` on a Linux on-air computer. A Windows or Mac studio sees the same share somewhere else
(`Z:\`, `\\server\radio`, `/Volumes/radio`), so it says where, once, in **Settings → Library → This computer's
paths**:

| In the library | On this computer |
| --- | --- |
| `/mnt/radio` | `Z:\` (or `\\server\radio`, or `/Volumes/radio` on a Mac) |

**Add** a line (it suggests where the library's songs start), type or pick (**Folder…**) where that is here, and
**Test**: it looks for a few of the library's songs and says how many it found (and, for one it didn't, where it
looked). Then **Save**. From then on everything on that computer — playing, previews, waveforms, cue points, tags,
scans, Aertonn Import, category folders, takes, the time signal, voice tracks — opens the files where they are on
it, and whatever it adds (a scan, a file picked or dropped) is kept as the library's path, so every studio finds it.
The other programs on the computer (Production, Rec, Import) use the same settings. A computer that sees the music under
the library's own paths leaves it empty.

The share has to be a folder on the computer: on Linux mount it (e.g. in `/etc/fstab`:
`//server/radio /mnt/radio cifs credentials=/etc/radio.cred,uid=1000,iocharset=utf8 0 0`), not an `smb://` address
of the file manager; on Windows a mapped drive or `\\server\share`; on a Mac it appears under `/Volumes`.

Playing from a share, the on-air program reads the next item (and the one after it) into memory while the current
one plays, and plays it from there: for an item read into memory, a share or a Wi-Fi link that stops answering for a
while is not heard. Files over 80 MB, and an item started before it could be read (the first after pressing Play, or
one skipped to at once), play from the file as before. Even so, an on-air computer is best on a cable,
or with its own copy of the music (its paths pointing at the copy).

### Several computers on air: one on air, the others standby

**Several stations in one library.** One library can hold several stations: the music and the users are shared,
and each station has its own schedule, daily playlists, settings, cartwalls and history. In Aertonn Production,
**Station → New station…** makes one (it starts with a copy of the current station's settings, without its stream
server, RDS name or website upload, and an empty schedule). Production's log-in has a **Station** list when there are
several, and **Station → Work on** switches later (Production starts again on it, still logged in). Each studio's on-air program
chooses its station in **Settings → General → Station**; it applies the next time it starts, and the playlist saved for
the old station isn't put back (the box shows once there are two stations). In **Users**, a user can be limited to some
stations. An admin of all stations manages everyone; an admin limited to one station (its own admin) does everything
there and nothing with the other stations' schedules, settings or users (the music library, categories and import are
shared by all), and in Users sees and manages only that station's users (and adds users only for it); nobody changes
their own stations.

With a shared MySQL library every computer running Aertonn Broadcast for the station knows the others. **One is on
air**; the others are **standby**: ready and silent — no playlist, no time signal, no stream, nothing in the play
history — with an amber **STANDBY** bar at the top saying which computer is on air and what it is playing. One going on
air in another's place streams if that one was streaming. The
first to start goes on air. On the one on air the **STUDIO** lamp lists the standby computers;
Aertonn Production's status bar shows them too.

- **Take on air** (or Play) on a standby computer puts it on air, after asking: the one on air stops and goes
  standby. In AUTO it starts the hour now from the item planned for now (what you put in its playlist yourself
  plays first).
- **By itself**: when the computer on air hasn't answered for 15 s (it crashed, was switched off, lost the network),
  a standby one goes on air. Settings → Safety → *Several computers on air*: on or off, and after how long, for each
  computer. A computer that should never take over (a production computer with Broadcast open) has it off.
- A computer cut off from the network keeps playing, as it can't know another took over: until it is back, both
  play. Then it finds the other on air and goes standby.
- Carts still play on a standby computer (its own sound card), but don't go in the play history.

Every studio has to run the same version: the database is upgraded by the first one to start the new version, and
an older one then can't open it until it is updated.

### GPIO (the desk's faders and lights)

Settings → **GPIO**: a serial port's control lines (a USB serial adapter works). **Inputs** CTS (pin 8), DSR (6) and
DCD (1): a contact between the line and DTR (4) or RTS (7) — for each, what happens when it **closes** and when it
**opens**: *Play (fader start)*, *Next*, *Stop*, *Pause / carry on*, *Cart* N of the cartwall on screen, or nothing.
The usual fader start: CTS closes → Play; opens (fader down) → Next or nothing. A contact that bounces counts once;
Next, Stop and Pause aren't done while an advert is on air. **Outputs** DTR and RTS are on while *something plays*,
*an advert* is on air, *a live input or stream* is on air, or there is *silence*; one not used is held on, as the
supply of the input contacts. **Test the inputs** shows them changing as you move the faders.

**Network:** a GPIO-to-network box or a desk that sends texts. It listens on a port (TCP: a line each; UDP: a
message each): set the **text** that does each thing (e.g. `FADER1_ON` → Play; case doesn't matter), and the texts
**sent when a signal starts and ends** (e.g. `ONAIR_ON` / `ONAIR_OFF`) — to every TCP connection and, if set, by UDP
to an address. **Only from** takes the addresses allowed (empty: any): anyone who can reach the port can press Play,
so keep it to the station's network.

**MIDI** (Linux and Windows): a desk or controller (a digital mixer, a DJ or pad controller). Each **note** or
**controller (CC)** — its channel (0 = any) and number — does something when **pressed** (note on; a controller from
the middle up) and when **released**; a fader counts once each way. **Lights:** a note or controller sent on (127)
when a signal starts and off when it ends, to light the controller's buttons. A DJ controller may need its MIDI mode
switched on.

For both, **Listen** shows what arrives as you press a button or move a fader, and **Add the last received** puts it
in the list (set to Play: choose what it does), so nothing has to be typed. Serial, network and MIDI can be used
together.

On a RØDECaster Pro II or Duo, choose the console’s MIDI input (often **MIDI Function**) and use **Listen** with a
SMART Pad configured to send MIDI. If the pad sends only one CC message per press, set **CC trigger value** to the
value shown in Listen. Each matching message then runs the press action. Leave the value at **−1** for a continuous
fader and use its press and release actions. [RØDE MIDI reference](https://help.rode.com/hc/en-us/articles/8565481010063-MIDI-Triggers-for-R%C3%98DECaster-Pro-II-Duo)

For three-deck playout, use **Target deck** on each transport mapping. **Main transport** follows the regular queue.
Choose **Deck A**, **Deck B**, or **Deck C** to start its displayed queued item or resume that deck. **Pause / carry on**
and **Next** apply when that deck is on air. Next starts the next playlist item using its usual deck assignment.
**Stop** applies to the selected deck's on-air item or its outgoing tail. Cart mappings
still use the selected cart number. A deck-specific command needs three-deck mode.

For D&R models with a vendor keyboard mapper, send the same keys configured under **Settings → Shortcuts** while
Broadcast has focus. Confirm the model and its control protocol before setting up direct console integration. The
Audioarts AIR-1's documented On-Air relay can provide a mic-live indication through compatible GPIO hardware.
[D&R Airlite manual](https://www.bax-shop.nl/downloads/products/9000-0042-4068/airlite_manual_v1.1.pdf)
· [Audioarts AIR-1 documentation](https://support.wheatstone.com/portal/en/kb/articles/audioarts-air-1-manual)

### D&R Airlite Mk2

Run D&R Airlite Control on the Windows computer connected to the console's USB-main port. In **Broadcast →
Settings → GPIO → D&R AIRLITE**, enable the integration and select the Windows x86 `airlite.dll` from the D&R
SDK. The Windows package includes a helper for that DLL. Obtain the DLL separately from D&R. Use `127.0.0.1`
when Airlite Control is on the same PC. The receive port matches **CUSTOM** (19550 by default), and the send
port matches **LISTEN** (19551). Configure the audio outputs separately under **Settings → Audio**.

- Use one **Channel start** input per console module that controls a deck. Set the input number to the module number,
  then set **Target deck** to the Aertonn deck routed to that module. For example, if A, B and C are routed to USB
  modules 4, 5 and 6, use input numbers 4, 5 and 6. Set **On** to **Play** and choose the desired **Off** action.
  Use **Channel ON** or **Fader** in place of **Channel start** if those are the edges you want to use.
- Bank A switches are 1–8 and bank B switches are 9–16. Assign **Cart** on the press edge and set the cart number.
  Add a light on the same switch and set its **Cart** to that cart number. Choose **Loaded color** and **Playing color**
  from Off, Red, and Green. The defaults are green when loaded and red during playback. An empty cart is dark.
  Set **Cart** to 0 to use a Broadcast signal for the light.
- To PFL an upcoming track, add a **Channel CUE** input for the module and choose the matching **PFL deck**.
  Choose deck A for Solo. Aertonn uses its separate Preview output. Set up that output and the console's
  monitoring route before using PFL.

The bridge seeds input states from Airlite Control at startup so a fader that is already up does not start
playback. Close or disable another application using the same CUSTOM receive port before enabling Aertonn.
During a normal Broadcast close or when you disable the integration, the bridge sends an off command to the button lights it controlled.
[Airlite Control setup](https://www.bax-shop.nl/downloads/products/9000-0042-4068/airlite_manual_v1.1.pdf)

### Stream Deck

On Windows, extract the Aertonn portable ZIP and open `com.aertonn.broadcast.streamDeckPlugin` beside
`AertonnBroadcast.exe`. Confirm installation in Stream Deck 7.1 or later. In **Broadcast → Settings → Remote**,
turn on **Enable Stream Deck control on this computer** and save.

In the Stream Deck app, find **Aertonn** in the actions list and drag Play, Pause / Resume, Next, Stop, Automation
mode, or Cart onto a key. Select a Cart key to set its slot. The keys show player and cart state, and the connection
works while another app has focus. Broadcast still enforces its commercial and control locks.

Select a Play, Pause / Resume, Next, or Stop key and set **Target deck** to **Main transport**, **Deck A**,
**Deck B**, or **Deck C**. Main transport is the default and works in Solo. Deck-specific keys show the
selected letter and use the same three-deck transport as MIDI and Airlite.

For keyboard shortcuts, add a **System → Hotkey** action and enter the shortcut shown in **Broadcast → Settings →
Shortcuts**. The defaults are **F5** for Play, **F6** for Pause/Resume, **F7** for Next, and **F8** for Stop. Assign
a shortcut in Broadcast before mapping a cart key. These actions require Broadcast to have keyboard focus.
[Elgato Hotkey setup](https://help.elgato.com/hc/en-us/articles/360028234471-Elgato-Stream-Deck-System-Actions-Hotkey-Open-Website-Multimedia)

### Updates

When a new version is out, a green **Update available** button appears (Settings → About to check now). Click it to
install (Windows: the app restarts on the new version; Linux: it asks for the password, then offers a restart).

---

## 2. Aertonn Production

The station's production program, laid out as a workstation: a **menu** (File, Library, Programming, Traffic,
Station, Help) and a **toolbar** at the top; the **tools** on the left (Home · Library: songs, categories, import ·
Programming: hour templates, daily playlists, events · Traffic: ad breaks, clients and campaigns · Station: settings,
cartwalls, users), with **Now playing** (from every studio's play history, and this hour's template) and the **station**
box under them; the chosen tool in the middle; a **status bar** at the bottom (version, station, database, user,
unsaved changes, date and time). What is changed in another program or on another computer (an import, new categories, new songs)
shows by itself within half a minute; **⟳ Refresh** in the toolbar (F5) reads it all again now.

It opens on **Home**: the clock, what is on air, **today** (hours planned, ad breaks and adverts booked, events,
voice tracks), what **needs attention** (missing files, songs without a category, hours without a template,
campaigns ending this week, unsaved changes, and **tomorrow's daily playlists** — hours not made yet, empty or more than
3 minutes short, files not found, an ad break's advert or an event's file that would be left out; checked every 10
minutes, also sent as an alert from the hour set in Station settings → Alerts, with alerts on and a channel set), the **library**, the **database** and **this computer** (system,
processor, memory, free disk, how long it has been on). **Songs** shows the whole library (search, categories,
tempo and energy, tags). Double-click a song (or select it and press Space or ▶ at the bottom) to listen, on this
computer's Preview output; right-click → **Edit cue points…** (the waveform, Cue In, Intro, Outro, Mix, Cue Out —
saved for every studio, the playout takes them within a minute) or **Edit tags…**. The status bar says which
computer is on air and which are standby.

### The station (Station and Library, on the left)

- **Station settings** — name and logo, **time zone**, genre, website, FM or web radio, money sign; crossfades,
  **auto cue** (on: the computer on air gives the songs coming up with no cue points theirs from their sound — Cue In
  past the silence at the start, Cue Out before the silence at the end, Mix where a fade-out has gone quiet — kept in
  the library for every studio and counted by the daily playlists; hand-set cue points always stay, and editing auto
  cue's makes them yours; off: auto cue's are left out) and
  loudness; time signal; silence detection and fill music; other music folders; streaming server (and *When the sound
  card stops*: so many seconds after the sound card stops, the stream sends a fallback file, a station ID or "we'll be right back",
  looped, until the card plays again: the stream has a clock of its own, so the listeners stay connected); RDS texts (PS, radio text, RT+);
  website now playing; alerts; **takes** (below); days of daily playlists made ahead and row colours. Saved for every studio: each
  playout takes them within a minute. The **time zone** is where the station is on air (*Each computer's own* by
  default): with one set, the schedule, daily playlists, time signal and takes, clock, logs, as-run and reports go by
  the station's time whatever a studio's or server's clock says, and the date line shows it (*· Atlantic/Azores*);
  each program takes a change the next time it starts (Broadcast and Production say so), and backups keep the computer's clock.
  History kept before the zone was set stays in the computer's time it was written in.
- **Categories** — the library's categories. Every station has the same eight at the top, which can't be renamed,
  moved or deleted: **Music**, **Jingles**, **Promos**, **ProgAutor** (shows recorded outside), **Fillers**,
  **Redação** (news), **Spots** (adverts) and **Takes** (voice inserts: the time, the temperature… as if a host were
  there). Make your own under them (*New under it*: Music › 80s, Spots › Clients…) or beside them at the top (*New at
  the top*, with its kind: music, jingle, advert or other); those can be renamed, moved and deleted like any other.
  Each has its colour and folders.
  **⟳ Scan its folders now** (with a category selected) looks for songs added to or taken out of its folders straight
  away; the on-air program also watches those folders and scans them by itself. **Removing** a folder from a
  category, or deleting a category, takes its songs out of it (also those that were only *also in* it); they go back
  to the category of a folder above (Music for Music/80s), if there is one. Their other categories stay.
- **Cartwalls** — the cartwalls every studio plays: New, Copy, Rename, Delete; click a cart to give it a file
  (or drop one on it), a colour and an icon, and listen to it.
- **Import music** — Aertonn Import, inside Production.
- **Users** — the station's users and what each may do (below).

### Users and permissions

For a single operator, an administrator with **Users** permission and access to all stations can choose
**Station → Users → Turn off sign-in**. Restart the Aertonn apps to use the new mode. Existing accounts are kept and
**Turn on sign-in** restores their permissions. While sign-in is off, the web remote is available only on the Broadcast
computer.

By default, Production requires a station user to sign in. **File → Broadcast sign-in preferences…** sets the startup account
for Broadcast on this computer. Enter that DJ's password to enable automatic sign-in, or choose **No default account**
to clear the preference.

File → **Switch user…** changes the user, File → **Log out** saves the changes and covers Production
with the log-in until someone logs in (or **Close**). Each user has a name, a password and the
**permissions** ticked for them; Production shows only the tools, menus and buttons they may use:

| Permission | Lets them |
| --- | --- |
| On air | the on-air program in the studio: playing, the playlist, the cartwall, the microphone |
| Library | songs, categories, importing music (and Aertonn Import) |
| Programming | hour templates, daily playlists, events |
| Voice tracks | record voice tracks (they see the daily playlists, but can't change the songs) |
| Traffic | ad breaks, clients and campaigns |
| Station | the station's settings and cartwalls |
| Users | add and change users |
| This computer's settings | open a playout's own Settings (sound cards, database, keys…) |
| Web remote | control a playout from a phone |
| Stream | start and stop the internet stream by hand (STREAM, its menu or key); it still starts by itself when it should. Admins and technicians (Station or This computer's settings) got it with the update; presenters don't have it |

**Everything** and **Presenter** (on air, voice tracks and web remote) tick the usual sets. **New user** → a name, a password
→ **Save user**; to change a password type a new one (empty keeps it). Untick *May log in* to stop someone without
deleting them. You can't delete or lock out yourself, nor take away your own *Users*. Passwords are kept only as a
secure hash (PBKDF2): a forgotten one is set again by another user with *Users*.

### Listeners

Station settings → **Streaming** → *Count the listeners*: every minute the computer on air (never a standby one) reads
how many listen from the Icecast (`status-json.xsl`) or Shoutcast (`statistics?json=1`, `7.html`) server's public
statistics, no password needed, and keeps it in the database. *Statistics from*: empty for the stream server above, or
another server's address (a stream from another encoder). *Mount points counted*: empty for the stream's, several
added up (`/live, /live.aac`), `*` for every mount of the server. The **LISTENERS** lamp in Broadcast's status bar shows the
number now (point at it for the server, or why it can't be read).

**Station → Listeners** shows a day hour by hour (the bar is the average; point at it for the most and fewest), and for
the hour clicked what played in it with the listeners when each item started. Home shows the listeners now.

### Music report

**Library → Music report**: for the last 7, 30 or 90 days, the **most played songs** and **artists** (what really went
on air: the as-run log), the **songs played by category** (each one's share, by the song's own category), the **hour
targets kept** (for each target of a template, how many of the hours it was on that went by kept it, by what played,
e.g. *Hits · at least 4 an hour of Music › Portugal: 118 of 124 hours*) and **not played for a while**: a category and
a number of days, the songs not played in that time or never, those rested longest first — to refresh the rotation.

### The studios' logs

Each studio computer (on air or standby) sends its log to the library every 15 seconds (also what its watchdog, Aertonn Rec and Production
write in it on that computer), and what it couldn't send while the database was away once it is back. **Station →
Studios**: a computer and a day, its lines with the problems in red (the sound stalling, the database or the stream
lost, silence, restarts, alerts, errors), **Only problems**, a search, and **Save as file…** to send them on. Kept 14
days (each computer keeps its own files too). Home → *Needs attention* lists each computer with problems in the last
hour, and what is risky in a studio's setup (on Wi-Fi, on battery); with a shared library, the studios in the status
bar say it too.

### Downloads (the news)

**Station → Downloads**: files fetched again and again, such as the news bulletin an agency puts on its website
every hour. Each has a name, where it comes from — **a page with a link to the file** (the first link on it that
matches the pattern; as it is, the first address ending in `.mp3`), **the file's own address**, or **an FTP server**
(a user and password if it asks for one) — where it is **saved** (always the same file: put that file in the hour
templates and events), and **when**: every so many minutes, or at set minutes past each hour (e.g. *2, 32*, a little
after the source puts a new one up). **Test** fetches it here and says what it found and how long it plays.

The computer on air fetches them (a standby one never does): checked first (it must play, for at least the shortest
time set), then put in place when it isn't on air; the same file again only counts as fresh, and a failed fetch is
tried again every 2 minutes, the old file staying. A file not fetched for its **too old** time is passed over on air
(no yesterday's news), with a line in the log and an alert.

### ERC quotas (Portuguese music)

The Lei da Rádio (Lei n.º 54/2010, changed by Lei n.º 16/2024, art. 41.º–47.º) asks, of the songs a station plays in a
month: at least **30 %** Portuguese music; of the Portuguese music, at least **60 %** in Portuguese performed by EU
citizens and at least **35 %** first edited in the last 12 months. The same percentages must also be met **Monday to
Friday from 7:00 to 20:00**. Every month the station sends the ERC the list of what it played (art. 47.º-B), through
its portal (portalradios.erc.pt).

**Classifying the songs.** Each song has: *Portuguese music* (yes / no), the *language* it is sung in (pt-PT, pt-BR,
en…), the *performer's country* and its *first edition* (yyyy-mm-dd, yyyy-mm or yyyy; empty: the year tag). Give them
to a whole category in **Categories** (e.g. Music › Portuguese: Portuguese music, pt-PT, Portugal): its songs, new
ones too, and the categories under it take them. A song can say otherwise: **Songs** → select → right-click → **ERC
classification…** (several at once: what differs between them can be left as it is).

**Production → Programming → ERC quotas** shows, for a period (*Last month*, *This month* or any dates), the three quotas for
the whole period and for Monday–Friday 7–20h, green when met and red when not, with how many songs of how many.
When the period isn't over yet it also shows them **with the daily playlists still to play**, so a shortfall can be
fixed before the month ends. **Songs to classify** lists what went on air (or is planned) without the ERC's details —
until classified they count as not Portuguese — select them and **Classify…**, or **🔎 Look up on MusicBrainz…**:
each song is looked for on MusicBrainz (musicbrainz.org, over the internet; the title is cleaned of what DJ edits add,
such as *[Extended Mix]* or *124 -*) for the performer's country, the language of the lyrics and the first edition, and
it suggests Portuguese music when the song is sung in Portuguese or by a Portuguese performer. You see what it found
for each song and untick what isn't right; only what is ticked is saved, and what MusicBrainz doesn't know isn't
changed. Songs that went on air from **files outside the library** can't be classified until they are in it: select
them and **Add to the library, in** a category. For the daily playlists to plan to the quotas they need classified
songs to choose from: in **Songs**, select a category's songs → right-click → **ERC: look up on MusicBrainz…**
(about 3 seconds a song: MusicBrainz takes one question a second).

**Export for the ERC (XML)…** saves the file the ERC's portal takes: `ERCRATIO`, the station's **ALIAS**, a
`PLAYLIST` a day with each song's time, duration, artist, title, nationality, language, first edition, whether it is
Portuguese music and ISRC (ISO-8859-1). On the right: the program service's name at the ERC (ALIAS) and the
**countries with their ERC codes** (the ERC numbers countries its own way: Portugal is 045; copy the others from the
portal), and which are in the EU.

**Planning to the quotas.** With *Make the daily playlists meet the quotas* ticked (on the right; on by default), each
hour of the daily playlists is made to meet the three quotas on its own (a little above the minimums): when it has too
little Portuguese music, the next music line picks a Portuguese song (about one in three), and among those, songs in
Portuguese by EU performers and recent ones where those fall short — from the classified songs of each line's
category, as the rest rules allow. So Monday–Friday 7–20h is met too. A line whose category has no such songs is left
as it is; put Portuguese music in the categories your templates use.

### Song restrictions

**Songs** → select → right-click → **Restrictions…**: when a song may be picked automatically —

- **only from … until …** (a Christmas song in December; a new release from its release date);
- **on these days** and **at these hours** (no ballads before 10:00: untick 00–09);
- **at most N times a day** and **N times a week** (Monday to Sunday).

The daily playlists keep them always (a line whose songs are all restricted at that time is skipped and reported);
fill music keeps the dates, days and hours. Put in by hand (Daily playlists, the on-air playlist), a song plays all
the same. Songs with restrictions show ⏱ in the list; hover for what they are.

### Takes (the time and the temperature)

Takes are short recorded inserts the playout puts together **when they go on air**, so they are always right.
**Station settings → Takes**: the **folder** with them, and where the station is (latitude and longitude) for the
temperature, read every 10 minutes from Open-Meteo (free, no account).

| File | Says |
| --- | --- |
| `HRS00` … `HRS23` | the hour |
| `MIN01` … `MIN59` (`MIN00` optional) | the minutes |
| `HRS10_15` (optional) | the whole time in one file |
| `TMP0` … `TMP45`, `TMPM1` … `TMPM10` | the temperature (M: below zero) |

Any audio format, any case, with or without leading zeros (`HRS9` = `HRS09`); text after the number is fine
(`HRS10 dez horas.mp3`). The files can be in subfolders of the takes folder (`Horas`, `Minutos`, `Temperatura`).
Several recordings of the same (`HRS10a`, `HRS10b`) are taken at random. The time said is the
nearest minute when the take starts. In an hour template: **Add a line → 🕒 Time / temperature…** → *The time*, *The
temperature* or *The time and then the temperature*. Adding a category or folder whose files are takes asks the same
(or *Any one of its files, at random*). To change what a line says: select it → **🕒 Time / temperature…**.

A take whose files are missing is skipped, and the log says which file it needed (e.g. *no HRS10 + MIN15 file in the
takes folder*). A time-and-temperature take with only one of them says that one: without the `HRS`/`MIN` files, the
temperature; without the temperature, the time.

A category or folder line of takes kept *at random* plays **one of its files at random** (any temperature, any hour) —
Production warns about such a line on Home and in the template. The takes
folder can also be the time signal's hour folder (Station settings → Time signal): it says the hour with the `HRS`
file of that hour, never a temperature or minute file.

### The schedule

Five tools, on the left under Programming and Traffic. **Save** (in the toolbar, lit when something changed, or Ctrl+S) writes it to the database; the playout takes it
within a few seconds. If someone else saved meanwhile, you are asked before replacing theirs.

The calendars (Events, Ad breaks, Playlists) are a week grid: **click a cell** to place the selected item at that day
and time (click again to take it out), **drag** to do many cells, **click a time** for every day. *Rows every* and
*from minute* change the grid; **Add row** adds an exact time (e.g. `12:59:55`; `*:59:55` = that minute and second of
every hour, every day).

### Events

Something that plays at set times: a file, the **newest file in a folder** (e.g. the news, skipped if older than N
minutes), an internet stream, or an **input of the studio computer, live** (**Input…**: the desk's line, a satellite
receiver for the network news, a remote studio) for N minutes.

**A series** (under *A series: another file on some days*): a different file on some days, in the same slot. Give
a file (or a folder, or a stream) for each day of the week — a horoscope Monday to Sunday — and, with **Add a date**,
one for a particular day — an episode, a special for a holiday. On a day, the date's file plays, else that weekday's,
else the file in **Play** (left empty: the event is skipped that day, and the log says so). A date left empty means
nothing that day (no horoscope on Christmas Day). Past dates are shown greyed; **Remove past dates** clears them. The
event's stream time and folder age apply to the series' streams and folders too.

Choose how it starts:

- **Soft:** after the item on air ends. **May start N min early, at most N min late** makes it a window: it takes the
  first song end between those times (the playlist shows "between 8:05 and 8:20"); if none ends by the end of it, what
  is on air fades out. A traffic report "between 8:05 and 8:20" lands at a natural break instead of always after 8:10. A window never
  opens before its own hour (a 10:00 break stays in the 10 o'clock hour), and with the player stopped it waits for its time.
- **Hard:** on the second (what is on air fades out).
- **Ends at its time:** it ends exactly then, to the second — never later. The songs before it are adjusted; if the
  music would still run over, what is on air is faded at the moment the break has to start; if it would get there early,
  a short gap (up to 2 minutes: Station settings → Safety) is filled from the **Fillers** category (beds, short
  instrumentals), and a longer one with a song (from the station's music, even with fill music off) faded when the
  break starts. A break that ends at 10:00 is the last of the 09:00 hour (the daily playlists leave room for it there,
  and leave its end to it). With the time signal set to stop what plays, a break that ends on the hour ends as the pips
  start (09:59:54); after the pips, what was left of the 09:00 hour doesn't play: the 10:00 hour starts. Songs you
  add in front of it that don't fit are moved after it (in AUTO); one that couldn't start before it shows **WON'T
  PLAY** in the playlist (in MANUAL, or until it is moved), so the list shows what will really go on air.

and what the host may do with it in the playlist (remove/move, only move, or nothing).

### Shows

Programming → **Shows**: a name, the presenter, how long from each start, notes for the presenter, and its times on
the week calendar. **On air**: **Live** (a presenter in the studio) or **Automated** (it only names that part of the
day; AUTO goes on). Either way the show and the presenter go to RDS and the website (`{show}`, `{presenter}`).

- A **live** show doesn't take over by itself. When it starts and someone is logged in on air, a blue **SHOW** bar
  over the playlist and the presenter view (it opens) ask whether they are presenting it: **I'm here: ASSISTED** advances the queue without loading rotations until the show ends or they log out. **Keep AUTO** keeps automation running. If nobody is logged in, AUTO goes on, and
  whoever logs in during the show is asked.
- Nobody said they are there 2 minutes after the start: the log says so and an alert goes (Settings → Alerts, *A live
  show started and nobody said they are presenting it*). The station keeps playing in AUTO.
- Logging out during the show: AUTO again, and the playlist starts if it was waiting (also when paused). The show
  over, or another starting straight after it: AUTO again if it was ASSISTED, and the playlist starts if it was waiting.
  **Keep AUTO** switches AUTO on even if it was ASSISTED before the show.
- Times one after the other (every half hour, an hour each) are one show. Over the show's settings Production warns about a
  show that starts again before it ends, two shows at the same time and a live show without a presenter, and says how
  many hours a day live shows are on; also when saving, on Home and in tomorrow's check.

### Ad breaks

A break has a **running order**: jingles (**Jingle…**, a file), parts **from a category** (**From a category…**:
Jingles, Promos, Fillers, Spots… — any but Music — a different file each time the break goes on air, the one rested
longest) and **sections** (e.g. *Before the hour*), where the adverts booked in that section go; ▲ ▼ put them before
or after the adverts. *Play this jingle only when the section after it has adverts* makes a section opener. A break
with nothing booked is skipped. Place breaks on the calendar; start and lock options as for events (breaks are
locked by default). One that **ends at its time** is measured with everything in it — jingles, parts from a
category, adverts — and starts that long before. On the hour with the time signal set to stop what plays, the next
hour's first item, if it had only just started when the pips came, plays after them instead of being cut.

### Clients

- **Clients** (the name on the proof of broadcast) → their **Campaigns**: the advert files (several take turns), the
  **section**, the **position** (automatic, 1–5 from the start, 6–10 at the end), first and last day.
- The week grid shows the ad breaks; **click a break** to book the campaign there *every week* or *on that date only*.
  **In every break** books it in every break that has its section. **Remove the places with no break** tidies up
  after breaks were moved.
- **Certificate…** (under the clients): what was booked for the selected client against what went on air, spot by
  spot, for a period (*Last month*, *This month*, any dates) and one campaign or all: **On air** with the time it went
  out (a break that ends at its time starts a little before), **NOT ON AIR**, **On air, not booked**, **To come**.
  **Certificate to print…** opens it as a page to print or save as PDF for the client; **CSV…** for a spreadsheet.
  With Aertonn Rec recording the station, **▶ Listen** plays the selected advert as it went out, and **Save its
  audio…** saves it as an MP3 to send to the client (Aertonn Rec's folder on this computer, or **Change…** to
  where its recordings are, e.g. a shared folder). The Home page warns when yesterday's booked adverts didn't go on air.

### Playlists (hour templates)

A template is an hour's recipe: **lines played in order** (then from the top again until the hour is full). A line is
a song from a **library category** (Music, Gold, Music › 80s…; jingle and advert categories work too) or a file from
a **folder**. Place the template on the calendar: each row is an hour (drag to do many; click an hour for every
day). This is how you set up your shows: e.g. *Manhãs* on weekdays 07–10, *Tardes* 14–19.

**Seasons.** A summer or Christmas week: **Seasons…** adds one with its days of the year (every year; it may run over
the new year, e.g. 15 Dec – 6 Jan). Give a template that **Season** and place it as usual: on the season's days it
plays at its hours instead of the all-year template there; the other hours keep the all-year one. **Show the week** (above the
calendar) shows the week all year or in a season. The daily playlists of the hours a season changes are made again by
themselves when it starts and ends (unless changed by hand).

**Music rules.** Select a line to ask for its songs' **tempo** (1 slow … 5 fast) and **energy** (1 calm … 5 lively),
e.g. tempo 4–5 for the first song after the news. Set both on the songs in the library (select many, right-click →
*Tempo* / *Energy*; hover a song to see them). For the whole template:

- **Same artist not again within N hours** (0 = the artist rest time in Station settings → Safety).
- **Same album not again within N hours** (0 = no album rule).
- **Slow songs in a row, at most N** (slow = tempo 1–2; 0 = no limit).

The same song never comes back within the song rest time (Station settings → Safety). When a rule would leave nothing to play
it is let go for that song — the album first, then slow songs, then the artist — so the hour is always full; a line
whose tempo or energy no song has plays from its whole category, and Daily playlists says so.

**Targets for the hour** (under the music rules): by category (it takes in the ones under it), **at least N** songs an
hour (at least 4 Portuguese), **at most N** (at most 2 slow ones), or **in a row, at most N** (1: never two 80s songs
together) → **Add target**. The daily playlists are made to them where the template's lines have such songs (an *at
least* spread over the hour, sooner as it runs out); an hour that misses one says so in Daily playlists
(*Portugal: 3 songs, the target is at least 4*). The ERC quotas come first. Changing the targets makes the template's
hours again (those not changed by hand).

### Daily playlists

The hours as they will play, made from the templates:

- **The day** (◀ ▶, the date, **Today**) and its **24 hours** on the left, with each hour's template and length.
  ✎ = changed by hand (never made again by itself); ↻ = its template changed since it was made.
- **The hour**: every song and jingle in order with its start time and where it came from (template line and
  category), and the ad breaks (each advert with its client) and events in their place. The total is at the bottom.
  Items marked **OPTIONAL** play only if there is time. An hour made longer than the hour by hand marks the songs
  that would start after it ends **WON'T PLAY**: the playout leaves them out so the next hour starts on time.
- **What played**: ✓ and dimmed; the item on air **▶**, with a line saying how far ahead or behind the plan the
  playout is. Songs the playout added to keep time say *added on air to keep time*.
- **Build it song by song:** **Another song** (another pick from the same line), **▲ ▼**, **Remove**, or double-click
  a song in the library on the right to put it after the selected item. Each change is saved at once and marks the
  hour ✎.
- **Streams at a set time:** **Stream…** puts another station's stream in the hour: its address, when it starts
  (e.g. 14:00:00), on the dot (what is on air fades out) or after the item on air, and how long it plays. It is saved
  in the schedule as an event for that day only (Events lists it as *once: 20/10 14:00*), so the playout starts it on
  time like any event. Select it and **Remove** to take it out.
- **Or let your rules do it:** **Make this hour again** / **Make the day again** (hours changed by hand are kept,
  unless you make that hour again on purpose). Today and the next days (Station settings → Playlist)
  are always made; an hour whose template changes is made again within minutes unless it was changed by hand or is
  about to play.
- **📝 Note…** (select an item) and **📝 Hour note…**: a note for the presenter — what to announce, the sponsor to
  mention. The on-air program shows it while the item before plays and while it plays (an hour's note with its first
  item). Items with a note show 📝, hours 📝 in the list. An hour's note stays when the hour is made again.
- **Listen:** select an item and press **▶** (or double-click, or Space); right-click a library song → *Listen*. It
  plays on the Preview output only; a red warning appears if Preview is set to the on-air output.
- **Voice track…** (select a song): record your talk after it, as if you were live. **Start** plays the song's end;
  **Talk** (Space) starts recording — over its ending if you like; **Next song** (Enter) brings in the following item,
  under your voice if you keep talking; **Stop** (Space) ends the take. **Play it back** as on air, nudge where it
  starts over the song and where the next one comes in, **Record again** or **Save**. It is kept as an MP3 in the
  station's voice tracks folder (Station settings → Library; asked the first time) and in the library under
  **Takes**, and goes right after the song, shown 🗣. A voice track belongs to its song: removing or replacing the
  song takes it too, moving the song moves it, and on air it is skipped if the song can't play.
- **Segue…**: the segue editor for the selected item and the next (see the playlist above); the planned times follow.
- **Mix editor…**: the whole hour on one time line, each item on one of two lanes where it starts, the top of the hour
  as a red line and whether the hour ends early or runs over. Drag an item (or nudge it by a second or a tenth) to start
  it earlier over the end of the one before — this hour only; the one before plays on to its end, as under a voice
  track — or back to **Automatic**. Click to put the cursor and **Play from the cursor** to hear the hour from there
  through every join, on the Preview output. A double-click opens that join in the segue editor (cue points, for every
  time those songs play). Ad breaks and events from the schedule show but don't move here; on air an overlap counts only
  over the item it was set against, never over an ad break or event that ends up in between. **Save** keeps it as an
  edit of the hour.
- **Edit tags…** of the selected item (or right-click a library song): title, artist, album… written in the file. A
  song on air right now can't be edited until it ends.

The rules the songs are picked by: the songs rested longest first, a song not again within N hours and an artist not
within N minutes (Station settings → Safety → fill music), never the same artist twice in a row while another can play.

---

## 3. Aertonn Import

Brings a folder of music into the library, in categories. It asks for a user with the *Library* permission.

1. **Choose…** the folder (e.g. `D:\Music\Aertonn`).
2. **Into the category**: its name (by default the folder's), **Under** (one of the station's eight — Music by
   default — or a category under them), and the **Kind** for new categories (it follows the one it goes under).
3. **Folders inside become sub-categories**: none, or 1–3 levels (`Music/80s/Rock` → *Music › 80s › Rock*).
4. **Songs already in another category**: keep it and add this one too (a song can be in several), move them, or
   leave them as they are.
5. **Preview import** shows the categories it will make (NEW or ALREADY THERE) and, for each, the files, how many
   are in the library already and how many are in another category. Nothing is changed yet.
6. **Import** makes the categories, reads the songs, puts each in its category, and keeps each folder for its
   category: songs put there later get it too (the playout scans those folders by itself). **Stop** halts it;
   importing again finishes.

---

## 4. Aertonn Rec

The station's recorder (from *gravação*): it records what goes out, all day, every day, and keeps it. The Lei da
Rádio (art. 39.º) asks for the broadcasts to be recorded and kept at least 30 days. It doesn't need the library or a
user: it can run on the studio computer or on any other.

**What it records** (⚙ Settings → Source): an **input** of the computer — best, the desk's program output into the
sound card, so the microphones are in it — or the station's **stream** (a web address), which it opens again by
itself if it drops. *Start Aertonn Rec when I log in* makes it start recording on its own after a restart.

**The files** (Settings → Files): a folder with a folder a day inside it (`2026-10-21/RE_2026-10-21_10-00-00.mp3`),
a new file every 5–60 minutes from a set minute (each new file starts before the old one stops: nothing is lost),
MP3 (64–320 kbps, mono to halve the space) or WAV. Recordings older than **Kept for** are deleted by themselves; it
shows how much space a day and the whole period take. An optional **archive copy** (mono, low quality, in another
folder, e.g. a NAS) can be kept for months or always.

**The window** shows what is recorded (● REC and for how long, the file being written, the meters, the free space),
**🎧 Listen live** (to the *Listening* output: headphones, never an output that goes on air), and below, the
**recordings of a day**: pick a file and play it, or **Open folder**. **Export a stretch**: a day, a start and an end
time, MP3 or WAV → one file, cut to the second, taken from as many recordings as needed (a time the recorder was
stopped is left out and said so).

**Alerts** (Settings → Alerts): silence (or a stream that dropped) for longer than set, a recording that can't be
written, less than 2 GB free, and a "still recording" message once a day if wanted; by Telegram, e-mail or a web
address (**Send a test**). Closing the window asks first, because it stops the recording.

**Podcasts** (Settings → Podcasts): *Make the shows into podcast episodes* — once a show has ended and the recording
file that holds its end has closed (with hour-long files, up to an hour later; its times one after the other are one
show), its stretch of the recordings is saved as an MP3 (`Brunch 2026-11-04 11-00.mp3`) in
the podcast folder (*Podcasts* in the recordings' folder unless set), and `podcast.xml`, the feed podcast apps
subscribe to, lists the latest episodes (**Keep the latest** N; older ones are deleted, also where it is sent). Tick the shows wanted (none:
every show); the shows are those of the schedule the on-air program on this computer has. The feed's name, and the web
address where the folder is published, for its links. **Send each episode and the feed to** an FTP folder
(`ftp://server/podcasts/`, a folder that already exists) or a folder, with its user and password; one not sent (the
server away) is sent with the next check. **Make the last one now** makes the latest show that ended, with the saved
settings, to try it. What was made is remembered: nothing twice; a show with no recording is said in the log. Set the
feed's web address: podcast apps need it for the episodes' links.

---

## 5. Aertonn Tempo

The studio clock, for a screen the presenter can see: hours and minutes large, the seconds under them and in a ring of
60 lights lit round to the second, the hours as marks outside it, the station's name, the date and the time to the top
of the hour. On a studio computer it goes by the station's time and name as Broadcast keeps them there (the time zone in Production →
Station settings → General; from its next start); on a computer without Broadcast, by the computer's clock. When Broadcast runs on
the same computer, its red sign shows over the clock (**MIC LIVE**, **ON AIR · show**; out as soon as Broadcast closes).
Double-click or **F11**: full screen (**Esc** leaves it); it opens again on the screen it was on, full screen there if
it was, never over the on-air program on another screen. Right-click: the ON AIR sign and the time to the top of the hour on
or off, **Start with the computer**, Close. It needs neither the library nor a user.

---

## 6. Aertonn Online

The stream sender: it sends the station's sound to an Icecast or Shoutcast server and keeps it there, day and night.
Use it when the stream should carry the desk's program output (the microphones in it) rather than the playout's own
sound, or when a separate computer does the streaming. It doesn't need the library or a user.

**What it sends** (⚙ Settings → Source): an **input** of the computer (the desk's program output into the sound
card), or **another stream, relayed** (a web address). An input chosen by name is never swapped for another one when it
isn't there (a USB card unplugged): the stream goes on with silence, or the fallback file, until it is back. MP3 or Ogg
Vorbis, 32–320 kbps, mono or stereo; the stream's name, genre, website, description and a title for the players; listed
in the server's public directory only if ticked.

**The server** (Settings → Server): Icecast or Shoutcast, its address, port, mount, user (Icecast's is usually
`source`) and password. A whole address pasted (`http://host:8000/live`) is split into its parts. The settings file
that holds the passwords (`online.json`) can be read only by this computer's user. **A backup server**, used when the
main one fails a set number of times in a row.

**Staying on air** (Settings → Reconnect): a connection that fails or drops is made again at once, then every **N
seconds** (1–3600), for as long as it takes. A server that stops taking the stream for 20 seconds counts as dropped. On
the backup server, the main one is tried every minute and the stream goes back to it as soon as it answers, with no
gap (the new connection is made before the backup's is closed). While the source is silent (under the set level) or
sends nothing for **N seconds**, the **fallback file** goes out instead (looped; up to 80 MB, kept in memory); without
one, silence. Either way the server never sees the source stop and the listeners stay connected. An input or a
relayed stream that stops sending is opened again by itself.

**The window** shows the state (**● ONLINE**, *BACKUP*, *FALLBACK*, *SILENCE*; amber while connecting; red **OFF THE
AIR** with the time to the next attempt and why it failed: a wrong password or a mount in use, no answer, the server
too slow), how long it has been online, the server and format, the meters, **🎧 Listen live**, and **what happened
on** a day (every connection, drop, retry, silence, start and stop, kept 90 days). On the right, **today**: time
online and off the air, connections lost, the longest time off, listeners now and the most (from the server's
statistics), and what was sent.

**Alerts** (Settings → Alerts): off the internet for more than a set time, on the backup server, no sound from the
source, silence, and each one over, plus "still online" once a day if wanted; by Telegram, e-mail or a web address.

**Security** (Settings → Security): *Go online by itself when it opens* and *Start Aertonn Online when I log in*:
both together bring the station back on the internet after a power cut or a restart with nobody there. An optional
**lock password** is asked for to stop streaming, change the settings or close (only its hash is kept); once given,
it stays unlocked for a set number of minutes, or until **🔒 Lock**. Stopping and closing always ask first, and the
day's events keep who did what: started, stopped and closed by hand, settings changed, wrong passwords.

---

## 7. aertonn-import (command line)

```
aertonn-import                          scan the library's folders (Production → Station settings → Library)
aertonn-import /music /jingles          scan these folders
aertonn-import --db /path/library.db    an SQLite library file
aertonn-import --mysql user:password@server[:port]/database
aertonn-import --stats                  what is in the library
```

Only new and changed files are read, so it can run every few minutes from cron or Task Scheduler. Deleted files and
the songs of deleted folders are taken out; a drive or share that isn't connected is left alone.

---

## How do I…

- **…set up a weekday morning show?** Production → Playlists → New → name it, add its lines (e.g. Music, Music,
  Jingles, Gold), click the hours 07–10 Monday to Friday → Save. Check it on Daily playlists.
- **…put the adverts last in the hour?** Production → Ad breaks → New → running order with a section → Add row
  `*:00:00` and click it for every day → choose *Ends at its time*: it ends exactly on the hour, the last thing of the
  hour before → book the campaigns on the Clients tab.
- **…change a song in tomorrow's 09:00?** Production → Daily playlists → ▶ to tomorrow → 09:00 → select the song →
  Another song (or Remove and double-click one in the library).
- **…put a folder of songs in Gold?** Aertonn Import with that folder, *Into the category* Gold, no sub-categories.
  Or in the on-air program: Folders tab → right-click the folder → Category → Gold.
- **…give a presenter their own login?** Production → Station → Users → New user → their name and a password → **Presenter**
  → Save user. They can work on air, record voice tracks in Production and use the web remote, nothing else.
- **…send the ERC last month's music?** Production → ERC quotas → *Last month* → check the quotas and classify what is
  listed under *Songs to classify* → **Export for the ERC (XML)…** → upload the file in the ERC's portal.
- **…get the music report for the collecting society?** On-air program → Reports → Music played (royalties) → the
  month → Save as CSV.
- **…send an advertiser the proof of broadcast?** Reports → Adverts → the advertiser and dates → Save as a page to
  print → print to PDF.

## When something isn't right

- **The playlist doesn't match Aertonn Production.** Press **Clear** in the on-air program: the playlist refills from
  the plan, from the item planned for that moment. If it runs ahead or behind, the line above the hour in Daily
  playlists says by how much; it catches up by the next hour.
- **Only jingles and adverts play.** The songs' files have moved or been deleted: fix the categories' folders (Production → Categories)
  and click **Scan** in the on-air program's Library tab; songs that are gone are taken out of the library.
- **A song is skipped with "FileOpen".** The file isn't where the library says: scan again.
- **Something went wrong on air.** Settings → Safety → **Open log folder**: one file a day of what played, warnings and
  restarts. Production → Station settings → Alerts can tell you by Telegram or e-mail.

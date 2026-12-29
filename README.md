# HoloMahjong English

An unofficial English fan translation for the Windows version of HoloMahjong.

**[Download the latest release](https://github.com/Karan-Vess/holomahjong-english/releases)** for HoloMahjong 1.1.0 on Windows. The newest release is at the top of the page, with installation steps and the ZIP download.

[Browse the patcher source and build instructions](patcher/).

> **Account risk**  
> The game developer or service provider may enforce its terms of service, including by suspending or banning the account you use with this patch. You take full responsibility for using the patch and for any consequences to your account. If you are unwilling to accept that risk, do not install the patch.

## What’s translated

The current playtest covers editable menus, missions, tutorials, character stories, dialogue, voice transcripts, and selected image labels. Some stylized graphics, stamps, hardcoded messages, and the opening movie remain in Japanese. Voice audio remains Japanese.

## How the patcher works

Install and update HoloMahjong through the official launcher. **On a fresh install and after maintenance**, start the Japanese client, finish downloading game data, reach Home, then close it. Maintenance can change game data even when the version number stays the same.

1. **Setup checks the game build.** It compares the installed files with the build supported by the patch. Setup and the English shortcut both check the downloaded Japanese catalog and required cache files. They can detect a data update once the Japanese client has downloaded it.
2. **Setup builds the English files locally.** The ZIP contains binary patches for the game assets. Setup applies those patches to copies of the files you already have and puts the result in `Translation\English`. For the executable and most assets, it uses NTFS hard links, which let both launch paths share the same files on disk.
3. **The English shortcut checks compatibility and launches the original `HoloMahjong.exe` from the linked folder.** The game loads the English assets from that folder. The regular shortcut continues to load the Japanese installation. Patch updates reuse the same English folder and shortcut.

## How the translation works

HoloMahjong stores menus, missions, story scripts, and voice transcripts as game data. The patch changes the relevant text entries so the game displays English through its own menus and dialogue boxes. For selected labels that are part of an image, it supplies an edited sprite. A local Unity asset catalog tells the English launch which translated bundles to load. Dialogue still uses the game’s scene controls and voice cues, and the original Japanese audio plays as usual.

### Gameplay and competitive play

The patch changes presentation only. The original game code still controls the rules, tile draws, scoring, matchmaking, and progression. The English client makes the same information and controls available as the Japanese client. As distributed, the patch cannot grant a mechanical advantage in a match. It cannot reveal hidden tiles, add gameplay assists, or change scores or rewards.

## Why there’s an account risk

The English launch uses modified game assets while connecting to the official service with your usual account. The service operator sets and enforces its rules on client modifications, and its treatment of this specific patch is unknown. A suspension or ban would apply to the account, so it could also affect play through the regular Japanese shortcut. Setup requires you to acknowledge that risk before installing.

## Rights holder contact

If you represent the developer, publisher, or a rights holder and have a concern about this patch, please [open a GitHub issue](https://github.com/Karan-Vess/holomahjong-english/issues/new) with a brief note. If the matter is sensitive, just say you’d prefer to discuss it privately.

## Feedback

If you find a bug, typo, awkward line, or layout issue, please include the game and patch versions, the screen or story name, and steps to reproduce it if possible. Please crop out account IDs and other personal information. [Open an issue](https://github.com/Karan-Vess/holomahjong-english/issues/new).

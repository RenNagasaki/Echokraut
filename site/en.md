---
tagline: Voices the unvoiced NPC dialogue of Final Fantasy XIV with text-to-speech.
summary: Echokraut is a free, unofficial Dalamud plugin for Final Fantasy XIV. It voices NPC dialogue, battle talk, speech bubbles and chat with a local or remote TTS engine.
---

## features

- **Dialogue voicing:** Unvoiced NPC dialogue, battle talk, retainers and your own dialogue choices are read aloud, each switchable on its own.
- **3D chat and bubbles:** Chat messages and NPC speech bubbles play in 3D space, so only speakers near you are audible.
- **Auto-advance:** Dialogue moves on by itself when the voiced line ends, so unvoiced cutscenes play like voiced ones.
- **Automatic voice matching:** NPCs get a voice by name, then by race and gender, with a narrator voice as the last fallback.
- **Two TTS engines:** EchokrauTTS and AllTalk_TTS run on your own machine, on another machine, or not at all in audio-files-only mode.
- **Native game UI:** Every window is a native FFXIV-style window, translated into English, German, French and Japanese.

## details

Echokraut is a free, unofficial third-party plugin for the Dalamud plugin framework and is not affiliated with Square Enix. The speech comes from a TTS engine of your choice: EchokrauTTS, the default and built for Echokraut, or AllTalk_TTS, each in Local, Remote or Audio Files Only mode.

Most local sub-engines want an Nvidia GPU on Windows or an AMD GPU on Linux with 6 GB of VRAM or more. EchokrauTTS also ships the CPU sub-engine MOSS, which leaves the graphics card to the game at lower audio quality, and Remote mode moves generation to another machine entirely.

On install Echokraut downloads a curated pack of freely licensed reference voices. Generated lines can be cached on disk, shared through Google Drive and managed per NPC in the Voice Clip Manager, where you replay, regenerate or delete them.

While you talk to NPCs, Echokraut reports the dialogue line, its language and the speaking NPC to a community database, so missing lines can be added to the plugin's data. Your character name is replaced by a placeholder and chat is never sent; you can switch this off under Settings, General.

## install

1. Add this custom repository to Dalamud's experimental plugin sources:

```
https://raw.githubusercontent.com/RenNagasaki/MyDalamudPlugins/master/pluginmaster.json
```

2. Search for Echokraut in the Dalamud plugin installer and install it.
3. Follow the first-time wizard: choose the engine and mode, then configure and test it.
4. Open the settings at any time with `/ekconfig` and the Voice Clip Manager with `/ek`.

## requirements

- Final Fantasy XIV with XIVLauncher and Dalamud
- For local generation: an Nvidia GPU on Windows or an AMD GPU on Linux, 6 GB VRAM or more recommended
- Without a suitable GPU: the CPU sub-engine MOSS or a remote EchokrauTTS or AllTalk_TTS server

## faq

### Do I need a graphics card?

No. The CPU sub-engine MOSS of EchokrauTTS runs without one at lower audio quality, and Remote mode uses a server on another machine.

### Which game languages are supported?

English, German, French and Japanese game clients.

### Can I turn off the dialogue reporting?

Yes, under Settings, General. Your character name is never sent and chat is never included.

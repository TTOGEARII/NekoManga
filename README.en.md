# NekoManga (=^･ω･^=)

[한국어 README](README.md)

A Windows app that translates and letters black-and-white manga, removes censorship, and colorizes pages.
Drag in your images and click one button.

## Features

- 💬 **Translation and lettering** — Reads Japanese or Chinese speech bubbles, translates them, erases the original text, and letters the translation in its place.
  - Three translation methods: Local LLM (Ollama, on your own GPU) · Free LLM (OpenRouter, Groq, Gemini, NVIDIA and Google Translate in order, moving on when one is unavailable — free models only) · Paid LLM (DeepSeek, Grok, DeepL). Out of the box it uses Google Translate with no key.
  - A glossary keeps names and other fixed terms consistent. LLM translators also support a translation guide (honorifics, tone) and whole-chapter review.
  - Sign in to ChatGPT to translate dialogue together with the page image (Japanese → Korean), and to redraw titles and sound effects in lettering that resembles the original.
  - When erasing text over artwork leaves a smudge, SDXL can redraw just that area. You can put any area back individually.
  - If the same manga already has a translated edition, NekoManga can take that edition's speech bubbles instead of translating (for example, the Korean edition's bubbles onto an uncensored edition).
- 🙈 **Censorship removal** — Finds bars and mosaics and removes them. You can correct the detected areas before removal.
  - Restoration: Basic (fast) · Regeneration (SDXL) · Custom ComfyUI workflow
  - Regeneration lifts translucent black censors and reuses the drawing beneath.
- 🎨 **Automatic colorization** — Turns black-and-white pages into color. Add a color cover and the characters' colors follow it.
- 🗂 **Translate a whole artist folder** — Pick a folder of mixed works; NekoManga sorts them by language and translates the ones you choose into Korean, one by one. If you stop, it picks up at the remaining pages next time.

With censorship removal and translation both on, censorship is removed first, and translation and lettering run on the cleaned page. If translation fails, the censorship removal result is still saved.

## Installation

Download `NekoManga-win-Setup.exe` from the [latest release](https://github.com/TTOGEARII/NekoManga/releases/latest) and run it.

- On first launch, click **✦ Start setup!** in the setup window to download the AI models you need (about 0.8 GB).
  If your graphics card qualifies, the Regeneration engine (about 12 GB) is downloaded too. To use colorization, keep **Install colorization too** (about 5 GB) checked.
- The app starts and stops its AI engines by itself. When a new version is out, the app tells you and updates with one click.

**If the installer doesn't start** — it isn't code-signed, so it may be blocked.

- If "Windows protected your PC" appears, select **More info** → **Run anyway**.
- If nothing appears, your antivirus (V3, etc.) may be holding it. End `NekoManga-win-Setup.exe` in Task Manager, allow the file in your antivirus, and run it again.

### System requirements

| | Minimum (translation, lettering, censorship removal) | Recommended (with colorization and regeneration) |
|---|---|---|
| OS | 64-bit Windows 10 | 64-bit Windows 10 or 11 |
| RAM | 8 GB | 32 GB |
| GPU | Not required | NVIDIA RTX 20 series or newer, or AMD RX 6000 series or newer (Windows 11), with 8 GB+ VRAM |
| Disk space | 2 GB | 25 GB |

Setup checks your PC and tells you where to get any missing driver or runtime. GTX 10 series and older cards work, but slowly.

## Usage

1. Drag manga images or a folder into the window.
2. Turn on the features you want and click **✦ Start!**.
3. Only pages with detected censorship wait as **Pending review**. Double-click one, fix the red areas (what will be removed), and click **✔ Start censorship removal**. To send them all without editing, click **Process all pending**.
4. Results are saved in `foldername_neko` inside the source folder.

To fix a result, open **🔍 View & edit**:

- 🙈 **Decensor** — Edit the mask with the brush or eraser, then click **Erase** to redo censorship removal and lettering for that page only (the translation is not redone).
- 💬 **Lettering** — Select a bubble to change its text, position, size, or font.
- 🖌 **Retouch** — Clean up leftover text by hand with the brush, clone stamp, or fill. Retouching is saved separately, so it stays after a rerender.
- To fix translations on many pages, export them with **📑 CSV** in the main window, edit them, and import them back. Sound effects outside bubbles can be left out of the export.

To take bubbles from a translated edition, add your pages (the uncensored edition) to the list, pick the translated edition's folder with **📚** on the **💬 Translation** card, and start.
Censor marks in the translated edition are found with the censor detector and left out. This can't be combined with colorization.

To translate into English, open **⚙ Settings → 💬 Translation** and set **Translation language** to English. **Source language** can be Japanese, Chinese (Chinese editions of Japanese manga), or Auto-detect. Choose the interface language (Korean, English, 日本語) under **⚙ Settings → ℹ About**.
With Auto-detect, each job first reads a few pages to tell Japanese from Chinese.

ChatGPT translation, sound effects, chapter review and redrawing erased areas are under **⚙ Settings → ✨ Extras**. Each card shows whether the feature is ready and what is missing.
When a job ends, a summary above the list tells you what each feature did and what it couldn't do.

## For ComfyUI users

Open the app's ComfyUI with **⚙ Settings → ⚙ Engine → 🌐 Open ComfyUI screen**.
Workflows saved with **Export (API)** can be plugged into censorship removal or colorization: one `LoadImage` (for censorship removal, its alpha channel is the mask) and one `SaveImage`.

## Acknowledgments

- Text recognition: [manga-ocr-nar-small](https://huggingface.co/muscgab/manga-ocr-nar-small). **Its weights are licensed under CC BY-NC-SA 4.0 (non-commercial).** NekoManga is a non-commercial personal project and redistributes them unmodified, with the license and notice, in its model release.
  For commercial use, choose [Hayai OCR](https://huggingface.co/JustANormalTinkerer/hayai-ocr-v2.7-supernova) (Apache-2.0) under **⚙ Settings → 💬 Translation → Text recognition engine**.
- Chinese text recognition: [PP-OCRv6_manga](https://huggingface.co/Kellenok/PP-OCRv6_manga) (Apache-2.0). Choose Chinese or Auto-detect as the source language, then download it under **⚙ Settings → 📦 Components** (22 MB).
- Censorship detection and basic restoration: a C# port of the [Aletheia Lens](https://github.com/Cec1c/Aletheia-Lens) (GPL-3.0) pipeline, using the models that project publishes.
  Thanks also to [hent-AI](https://github.com/natethegreate/hent-AI), [DeepCreamPy](https://github.com/cookieY/DeepCreamPy), and [Mask R-CNN](https://github.com/matterport/Mask_RCNN).
- Erasing text on patterns: a C# port of the shift-map inpainting in the xphoto module of [OpenCV](https://github.com/opencv/opencv_contrib) (3-clause BSD).

## License

[GNU GPL v3](LICENSE). Models and third-party components the app downloads are subject to their own licenses.

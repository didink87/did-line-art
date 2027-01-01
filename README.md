# DID Line Art

DID Line Art is a Windows app that turns cutout photos (PNG or WebP with a transparent background) into vector line art. It saves every drawing as SVG for Illustrator, Inkscape or Figma and as DXF for CAD programs.

![Two photos next to the line art made from them: a quince with a leaf, and a cat](docs/example.jpg)

Everything runs on your own computer. An AI model (FLUX.2 klein 4B) redraws the photo as ink lines, then the app traces those lines into smooth Bezier curves. Your photos are never uploaded.

## What you need

- Windows 10 or 11, 64-bit
- For the Simple and Detail styles, an NVIDIA graphics card with about 3 GB of free video memory. Outline runs on any computer.
- 6 GB of free disk space while installing. The full install takes about 4.6 GB, Outline only about 0.7 GB.

I have only tested it on one laptop: Windows 11 with an RTX 4060 (8 GB). There, Detail takes about 13 seconds per photo and uses 2.4 GB of video memory. The first photo after installing took 41 seconds.

## Install

1. Download `DID-Line-Art-1.1.0.zip` from the [latest release](https://github.com/didink87/did-line-art/releases/latest).
2. Right-click it and choose Extract All.
3. Open the extracted folder, double-click `Install.cmd` and press Enter to accept the suggested folder.

The installer downloads Python and the AI model (3.8 GB in total), checks every file, and adds DID Line Art to the Start menu. You do not need administrator rights. If the connection drops, run `Install.cmd` again and it continues where it stopped.

The app has no code signing certificate, so Windows may show "Windows protected your PC" the first time. Choose More info, then Run anyway.

To install Outline only, without the AI download, open a terminal in the extracted folder and run `.\Install.cmd -OutlineOnly`.

To update, run the installer of the new version with the same folder. To remove the app, use Settings > Apps in Windows. Your photos and drawings stay.

## Use

![The app after tracing one photo](docs/app.png)

Pick a style, then drop photos or a folder onto the window, or use the two buttons. With several photos you see the progress of each one and of the whole batch. The drawings go into a `vector` folder next to your photo unless you choose another place under Save to.

| Style | What it draws |
| --- | --- |
| Outline | The outer contour |
| Simple | The contour and the main inner lines |
| Detail | Every visible part, such as pockets, buttons and leaf veins |

The background has to be transparent before you start. If it is not, remove it first with a background remover. People, animals, plants and furniture all work. Simple and Detail leave human faces blank.

The AI redraws letters as shapes that only look like text, so the app handles text on its own. With Keep text off, which is the default, text is left out of the drawing. With it on, the letters are traced from the photo. Very small print, such as newspaper columns, is not recognized as text and can remain as short lines.

In the SVG the lines are grouped as `outline`, `inner-lines`, `folds` and `text`. The DXF has the layers `OUTLINE`, `INNER_LINES`, `FOLDS` and `TEXT`.

### Edit the lines

Click Edit lines under a finished drawing, or Edit in the list of a batch. To change an older drawing, drop its SVG onto the window.

- Select: click a line, or drag a box around whole lines. Shift adds to the selection.
- Brush: paint over lines to select only the parts you touch. You can change the brush size, and Alt unselects.
- Leave the outline alone keeps the outer contour out of the selection.
- Delete removes the selected lines. Ctrl+Z undoes it.
- Two sliders set the thickness of the outline and of the detail lines.

The wheel zooms and the right mouse button pans. Save writes the SVG and the DXF again over the old ones.

Simple and Detail are redrawn by an AI model, so small details can differ from the photo. If the redraw does not follow the shape of the subject, the app tries again up to two times, then saves the closest result and asks you to check it.

Background removers often leave holes or half transparent patches inside the subject, especially on pale surfaces. Simple and Detail repair these. Outline uses the transparency as it is.

## Install by hand

Use these steps if you do not want to run the installer script.

1. Extract the release ZIP and copy `setup\app` to a folder of your choice.
2. Install [uv](https://docs.astral.sh/uv/getting-started/installation/), open a terminal in the `engine` folder and run:

   ```
   uv venv --python 3.12
   uv pip install --no-deps -r requirements.txt
   ```

3. For Simple and Detail, download [sd-master-96eeca1-bin-win-cuda12-x64.zip](https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1282-96eeca1/sd-master-96eeca1-bin-win-cuda12-x64.zip) and [cudart-sd-bin-win-cu12-x64.zip](https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1282-96eeca1/cudart-sd-bin-win-cu12-x64.zip), and extract both into `engine\models\sd`.
4. Download [flux-2-klein-4b-Q4_0.gguf](https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF/resolve/3b1f5a9dc3abb32238b053aeb3d823c30afdacbd/flux-2-klein-4b-Q4_0.gguf) and [full_encoder_small_decoder.safetensors](https://huggingface.co/black-forest-labs/FLUX.2-small-decoder/resolve/a3efc24f613ef42d9428af62fdbd6f5fd8856c4a/full_encoder_small_decoder.safetensors) into `engine\models`.
5. Open `DID Line Art.exe`.

## Command line

The engine also works without the app. Run this in the install folder:

```
engine\.venv\Scripts\python.exe engine\photo2vector.py photo.png --style detail -o drawings
```

You can pass several files or a folder. `--vram 1.5` lowers the video memory budget (the default is 2 GB) at the cost of a smaller redraw. There is one extra style here, `faces`, which also draws eyes, nose and mouth.

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Copy the three `.npy` files from `setup\app\engine\styles` in the release ZIP to `engine\styles`, because the repository leaves them out to stay small. Then run:

```
powershell -ExecutionPolicy Bypass -File tools\package.ps1 -Version 1.1.0
```

The finished ZIP is in `dist`. The app itself (C#, WPF) is in `src` and the engine (Python) is in `engine`.

The `.npy` files hold the style prompts in the form the model reads, so the app never has to load a text encoder. If you edit a prompt in `engine\styles\*.txt`, run `engine\freeze_styles.py` to compute them again.

## License

The source code is under the [MIT License](LICENSE). The AI model, the Python packages and the example photos have their own licenses, listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

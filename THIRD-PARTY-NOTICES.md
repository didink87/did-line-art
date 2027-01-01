# Third-party notices

The MIT license in this repository covers the DID Line Art source code. The parts below have their own licenses.

## Included in the release ZIP

| Part | License |
| --- | --- |
| [.NET 8 runtime and WPF](https://github.com/dotnet/wpf), inside `DID Line Art.exe` | MIT, with some Windows components under the [.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm) |
| `engine/text_detection.onnx`, the [PP-OCRv3 text detector](https://huggingface.co/opencv/text_detection_ppocr) by PaddleOCR, converted by OpenCV | Apache-2.0 |
| `engine/styles/*.npy`, prompt embeddings computed with [Qwen3-4B](https://huggingface.co/Qwen/Qwen3-4B) | Apache-2.0 |

## Downloaded by the installer from the original publishers

| Part | License |
| --- | --- |
| [FLUX.2 klein 4B](https://huggingface.co/black-forest-labs/FLUX.2-klein-4B) by Black Forest Labs, in the [GGUF conversion by leejet](https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF) | Apache-2.0 |
| [FLUX.2 small decoder](https://huggingface.co/black-forest-labs/FLUX.2-small-decoder) by Black Forest Labs | Apache-2.0 |
| [stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) | MIT |
| NVIDIA CUDA runtime libraries, in the stable-diffusion.cpp release | [NVIDIA CUDA EULA](https://docs.nvidia.com/cuda/eula/index.html) |
| [uv](https://github.com/astral-sh/uv), used during installation only | MIT or Apache-2.0 |
| [CPython](https://www.python.org/) 3.12, in the build by [python-build-standalone](https://github.com/astral-sh/python-build-standalone) | PSF-2.0 |
| [NumPy](https://numpy.org/), [SciPy](https://scipy.org/), [scikit-image](https://scikit-image.org/) | BSD-3-Clause |
| [OpenCV](https://opencv.org/) | Apache-2.0 |
| [ezdxf](https://ezdxf.mozman.at/) | MIT |

Each Python package keeps its license file in `engine/.venv/Lib/site-packages`.

## Photos in the documentation

| Photo | License |
| --- | --- |
| [Cat Stretch](https://commons.wikimedia.org/wiki/File:Cat_Stretch.png) by Lisafern | CC0 |
| [Quitte](https://commons.wikimedia.org/wiki/File:Quitte.png) by Zimtstern 2k | Public domain |

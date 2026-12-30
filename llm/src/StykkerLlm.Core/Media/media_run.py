"""StykkerLLM's image, sound and video models. Runs with the model's own Python.
One job:        python media_run.py --model <name> job.json
Stay loaded:    python media_run.py --model <name> --keep load.json   (then one path of a job.json per line on stdin, until it ends)
Prints one JSON object per line ({"stage": ...} or {"file": ...}); errors go to stderr."""
import atexit, contextlib, json, os, shutil, socket, subprocess, sys, time, urllib.error, urllib.request

JOB_FILE = os.path.abspath(sys.argv[-1])
WORK = os.path.dirname(JOB_FILE)
with open(JOB_FILE, encoding="utf-8") as fh:
    JOB = json.load(fh)
KEEP = "--keep" in sys.argv
MODEL, REQ = JOB["model"], JOB.get("request") or {}
SEED = int(REQ.get("seed", 0))
os.environ["HF_HUB_OFFLINE"] = "1"  # never download anything on its own
os.environ["USE_HUB_KERNELS"] = "NO"  # transformers would fetch extra kernels for models loaded onto the card
os.environ["TORCHDYNAMO_DISABLE"] = "1"
sys.path[:0] = [p for p in MODEL["importPaths"].split(";") if p]
_cache = os.path.join(os.path.dirname(MODEL["modelPath"]), "cache", "hf")  # a project's own Hugging Face cache
if os.path.isdir(_cache):
    os.environ["HF_HOME"] = _cache


def thumb(path):
    """A small preview beside the picture, for the gallery. Without Pillow the page shows the picture itself."""
    small = os.path.splitext(path)[0] + ".thumb.webp"
    if os.path.exists(small):
        return
    try:
        from PIL import Image
        with Image.open(path) as picture:
            picture.thumbnail((512, 512))
            picture.save(small + ".part", "WEBP", quality=80)
        os.replace(small + ".part", small)
    except Exception as e:
        print(f"no preview for {path}: {e}", file=sys.stderr)


def old_thumbs():
    """Previews for pictures from before there were any, a few per job."""
    if MODEL["family"] not in ("z-image", "ming-image", "qwen-image"):
        return
    with contextlib.suppress(OSError):
        root = os.path.dirname(WORK)
        missing = [os.path.join(root, d, f) for d in sorted(os.listdir(root), reverse=True) if os.path.isfile(os.path.join(root, d, "result.json"))
                   for f in os.listdir(os.path.join(root, d)) if f.startswith("result") and f.endswith(".png")
                   and not os.path.exists(os.path.join(root, d, f[:-4] + ".thumb.webp"))]
        for path in missing[:24]:
            thumb(path)


def say(**kw):
    if str(kw.get("file", "")).endswith(".png"):
        thumb(os.path.join(WORK, kw["file"]))
    print(json.dumps(kw), flush=True)
    check_stop()


class Stopped(Exception):
    pass


def check_stop():
    """A loaded model ends its job when this file appears, and stays loaded."""
    if KEEP and os.path.exists(os.path.join(WORK, "stop")):
        raise Stopped()


def write_wav(samples, rate, name="result.wav", seed=None):
    import wave
    import numpy as np
    x = np.asarray(samples, dtype="float64")
    x = np.atleast_2d(x)
    if x.shape[0] > x.shape[1]:
        x = x.T  # (time, channels)
    peak = float(np.abs(x).max()) if x.size else 0.0
    if peak == 0.0:
        raise RuntimeError("The model returned silence.")
    if peak > 1.0:
        x = x / peak
    with wave.open(os.path.join(WORK, name), "wb") as w:
        w.setnchannels(x.shape[0])
        w.setsampwidth(2)
        w.setframerate(int(rate))
        w.writeframes((x.T * 32767).round().astype("<i2").tobytes())
    say(file=name, seed=SEED if seed is None else seed)


def moss():
    say(stage="loading")
    import torch
    from moss_soundeffect_v2 import MossSoundEffectPipeline
    pipe = MossSoundEffectPipeline.from_pretrained(MODEL["modelPath"], torch_dtype=torch.bfloat16, device="cuda")
    save_memory(pipe, torch)
    moss_job(pipe)


def moss_job(pipe):
    say(stage="generating")
    count = max(1, int(REQ.get("count", 1)))
    for n in range(count):  # several versions of the same sound, the model loads only once
        def progress(steps):
            steps = list(steps)
            for i, step in enumerate(steps):
                say(percent=100 * (n * len(steps) + i) // (count * len(steps)))
                yield step

        audio = pipe(prompt=REQ["text"], seconds=REQ["seconds"], num_inference_steps=REQ["steps"], cfg_scale=REQ["cfg"], seed=SEED + n,
                     max_inference_seconds=30, progress_bar_cmd=progress)
        write_wav(audio[0].detach().float().cpu().numpy(), 48000, "result.wav" if count == 1 else f"result-{n + 1}.wav", SEED + n)


def save_memory(pipe, torch):
    """Encode the prompt first, then drop the text encoder (4 GB), and decode only the part that is used."""
    import gc
    engine, secs = pipe.engine, float(REQ["seconds"])
    decode, encode, known = engine.vae.decode, engine.prompter.encode_prompt, {}
    engine.vae.decode = lambda z: decode(z[:, :, :int(secs * 50) + 12].float())
    with torch.no_grad(), torch.autocast("cuda", dtype=torch.bfloat16):
        known[""] = encode("", positive=False, device=engine.device)
        full = f"{REQ['text'].strip()} duration: {round(secs, 1):.1f}s"
        known[full] = encode(full, positive=True, device=engine.device)
    engine.prompter.encode_prompt = lambda text, positive=True, device=None: known[text]
    engine.text_encoder = None
    engine.prompter.text_encoder = None
    gc.collect()
    torch.cuda.empty_cache()


def qwen():
    say(stage="loading")
    import torch
    from qwen_tts import Qwen3TTSModel
    model = Qwen3TTSModel.from_pretrained(MODEL["modelPath"], device_map="cuda:0", dtype=torch.bfloat16, attn_implementation="sdpa")
    if KEEP:
        return lambda: qwen_job(model, torch)
    qwen_job(model, torch)


def qwen_job(model, torch):
    say(stage="generating")
    torch.manual_seed(SEED)
    # About 12.5 tokens are one second: far more than any reading of the text needs, but an end if the model rambles on
    per_char = 6 if REQ["language"] in ("Chinese", "Japanese", "Korean") else 3
    limit = min(8192, max(300, per_char * len(REQ["text"])))
    if MODEL["family"] == "qwen-voice-design":
        wavs, rate = model.generate_voice_design(text=REQ["text"], language=REQ["language"], instruct=REQ["voice"], max_new_tokens=limit)
    else:
        voice = model.create_voice_clone_prompt(ref_audio=os.path.join(WORK, REQ["refAudio"]), ref_text=REQ["refText"])
        wavs, rate = model.generate_voice_clone(text=REQ["text"], language=REQ["language"], voice_clone_prompt=voice, max_new_tokens=limit)
    write_wav(wavs[0], rate)


NEGATIVE = "blurry, distorted, deformed, extra limbs, text, watermark, subtitles, static image, low quality"


def wan_graph(name):
    """The ComfyUI workflow in API form: first half high noise, second half low noise."""
    def n(kind, **inputs):
        return {"class_type": kind, "inputs": inputs}
    fast = bool(MODEL["loraHigh"])
    steps, cfg = (4, 1.0) if fast else (20, 3.5)
    half = steps // 2
    g = {
        "high": n("UNETLoader", unet_name=os.path.basename(MODEL["modelPath"]), weight_dtype="default"),
        "low": n("UNETLoader", unet_name=os.path.basename(MODEL["lowNoise"]), weight_dtype="default"),
        "clip": n("CLIPLoader", clip_name=os.path.basename(MODEL["textEncoder"]), type="wan", device="default"),
        "vae": n("VAELoader", vae_name=os.path.basename(MODEL["vae"])),
        "pos": n("CLIPTextEncode", clip=["clip", 0], text=REQ["text"]),
        "neg": n("CLIPTextEncode", clip=["clip", 0], text=NEGATIVE),
        "start": n("LoadImage", image=REQ["image"]),
    }
    high, low = ["high", 0], ["low", 0]
    if fast:
        g["lora_high"] = n("LoraLoaderModelOnly", model=high, lora_name=os.path.basename(MODEL["loraHigh"]), strength_model=1.0)
        g["lora_low"] = n("LoraLoaderModelOnly", model=low, lora_name=os.path.basename(MODEL["loraLow"]), strength_model=1.0)
        high, low = ["lora_high", 0], ["lora_low", 0]
    g["shift_high"] = n("ModelSamplingSD3", model=high, shift=5.0)
    g["shift_low"] = n("ModelSamplingSD3", model=low, shift=5.0)
    frames = max(1, round(REQ["seconds"] * 16 / 4)) * 4 + 1  # Wan wants 4n+1 frames at 16 fps
    video = dict(positive=["pos", 0], negative=["neg", 0], vae=["vae", 0], width=REQ["width"], height=REQ["height"], length=frames,
                 batch_size=1, start_image=["start", 0])
    if REQ["endImage"]:
        g["end"] = n("LoadImage", image=REQ["endImage"])
        g["cond"] = n("WanFirstLastFrameToVideo", end_image=["end", 0], **video)
    else:
        g["cond"] = n("WanImageToVideo", **video)
    common = dict(noise_seed=SEED, steps=steps, cfg=cfg, sampler_name="euler", scheduler="simple", positive=["cond", 0], negative=["cond", 1])
    g["first"] = n("KSamplerAdvanced", model=["shift_high", 0], add_noise="enable", latent_image=["cond", 2], start_at_step=0,
                   end_at_step=half, return_with_leftover_noise="enable", **common)
    g["second"] = n("KSamplerAdvanced", model=["shift_low", 0], add_noise="disable", latent_image=["first", 0], start_at_step=half,
                    end_at_step=steps, return_with_leftover_noise="disable", **common)
    g["images"] = n("VAEDecodeTiled", samples=["second", 0], vae=["vae", 0], tile_size=512, overlap=64, temporal_size=64, temporal_overlap=8)
    g["movie"] = n("CreateVideo", images=["images", 0], fps=16.0)
    g["save"] = n("SaveVideo", video=["movie", 0], filename_prefix=name, format="mp4", codec="h264", **{"format.codec": "h264"})
    return g


def ming_graph(name, seed):
    """Ming-Image-0.2-Design in ComfyUI's API form."""
    def n(kind, **inputs):
        return {"class_type": kind, "inputs": inputs}
    w, h = REQ["width"], REQ["height"]
    return {
        "unet": n("UNETLoader", unet_name=os.path.basename(MODEL["modelPath"]), weight_dtype="default"),
        "clip": n("CLIPLoader", clip_name=os.path.basename(MODEL["textEncoder"]), type="qwen_image", device="default"),
        "vae": n("VAELoader", vae_name=os.path.basename(MODEL["vae"])),
        "pos": n("CLIPTextEncode", clip=["clip", 0], text=REQ["text"]),
        "shift": n("ModelSamplingFlux", model=["unet", 0], max_shift=1.15, base_shift=0.5, width=w, height=h),
        "sigmas": n("BasicScheduler", model=["shift", 0], scheduler="simple", steps=12, denoise=1.0),
        "sampler": n("KSamplerSelect", sampler_name="euler"),
        "noise": n("RandomNoise", noise_seed=seed),
        "guide": n("BasicGuider", model=["shift", 0], conditioning=["pos", 0]),
        "empty": n("EmptyLatentImage", width=w, height=h, batch_size=1),
        "sample": n("SamplerCustomAdvanced", noise=["noise", 0], guider=["guide", 0], sampler=["sampler", 0], sigmas=["sigmas", 0], latent_image=["empty", 0]),
        "images": n("VAEDecode", samples=["sample", 0], vae=["vae", 0]),
        "save": n("SaveImage", images=["images", 0], filename_prefix=name),
    }


# Fixed by the makers: these eight steps are what the Turbo version was trained on
QWEN_SIGMAS = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0"


def qwen_image_graph(name, seed, images):
    """Qwen-Image 2.1 Turbo in ComfyUI's API form. images: files in ComfyUI's input folder; the first one is changed, the others help."""
    def n(kind, **inputs):
        return {"class_type": kind, "inputs": inputs}
    text = REQ["text"]
    if REQ.get("transparent"):
        text = f"This is an RGBA format image with transparency. {text.rstrip('. ')}. The image has an alpha channel and a transparent background."
    g = {
        "unet": n("UNETLoader", unet_name=os.path.basename(MODEL["modelPath"]), weight_dtype="default"),
        "clip": n("CLIPLoader", clip_name=os.path.basename(MODEL["textEncoder"]), type="qwen_image", device="default"),
        "vae": n("VAELoader", vae_name=os.path.basename(MODEL["vae"])),
        "pos": n("TextEncodeQwenImage21", clip=["clip", 0], vae=["vae", 0], prompt=text, negative_prompt="", resolution=1024),
        "cache": n("QwenImage21Cache", model=["unet", 0], device="auto", dtype="default"),
        "guide": n("CFGGuider", model=["cache", 0], positive=["pos", 0], negative=["pos", 1], cfg=1.0),
        "sigmas": n("ManualSigmas", sigmas=QWEN_SIGMAS),
        "sampler": n("KSamplerSelect", sampler_name="euler"),
        "noise": n("RandomNoise", noise_seed=seed),
        "empty": n("EmptyLatentImage", width=REQ["width"], height=REQ["height"], batch_size=1),
        "sample": n("SamplerCustomAdvanced", noise=["noise", 0], guider=["guide", 0], sampler=["sampler", 0], sigmas=["sigmas", 0], latent_image=["empty", 0]),
        "images": n("VAEDecode", samples=["sample", 0], vae=["vae", 0]),
        "save": n("SaveImage", images=["images", 0], filename_prefix=name),
    }
    if not REQ.get("transparent"):  # the model always paints an alpha channel, slightly see-through even when nobody asked
        g["solid"] = n("SplitImageWithAlpha", image=["images", 0])
        g["save"]["inputs"]["images"] = ["solid", 0]
    for i, file in enumerate(images, 1):
        g[f"image{i}"] = n("LoadImage", image=file)
        g["pos"]["inputs"][f"images.image_{i}"] = [f"image{i}", 0]
    if images:  # any other size than the image's own would shift the picture
        g["sample"]["inputs"]["latent_image"] = ["pos", 2]
    return g


def image_graph(name, seed, images):
    return qwen_image_graph(name, seed, images) if MODEL["family"] == "qwen-image" else ming_graph(name, seed)


def zimage():
    """One part after the other, each straight onto the card: together they fill the RAM of a 32 GB PC completely."""
    say(stage="loading")
    import gc
    import torch
    from diffusers import ZImageImg2ImgPipeline, ZImagePipeline, ZImageTransformer2DModel
    folder, bf16 = MODEL["modelPath"], torch.bfloat16

    def tidy():
        gc.collect()
        torch.cuda.empty_cache()

    # 1. The text, then drop the text encoder (8 GB)
    pipe = ZImagePipeline.from_pretrained(folder, transformer=None, vae=None, torch_dtype=bf16, device_map="cuda")
    with torch.no_grad():
        embeds, _ = pipe.encode_prompt(REQ["text"], device="cuda", do_classifier_free_guidance=False)
    del pipe
    tidy()

    # 2. The template, while the card is still empty
    kind = ZImageImg2ImgPipeline if REQ["image"] else ZImagePipeline
    pipe = kind.from_pretrained(folder, transformer=None, text_encoder=None, tokenizer=None, torch_dtype=bf16, device_map="cuda")
    count, size = max(1, int(REQ.get("count", 1))), (REQ["width"], REQ["height"])
    steps, more = 9, {}
    if REQ["image"]:
        from PIL import Image, ImageOps
        with Image.open(os.path.join(WORK, REQ["image"])) as picture:
            picture = ImageOps.fit(ImageOps.exif_transpose(picture).convert("RGB"), size, Image.LANCZOS)
        with torch.no_grad():
            known = pipe.vae.encode(pipe.image_processor.preprocess(picture, height=size[1], width=size[0]).to("cuda", bf16))
        pipe.vae.encode = lambda _image: known
        steps, more = 16, {"image": picture, "strength": REQ["strength"]}
        tidy()
    runs = max(1, int(steps * REQ["strength"])) if more else steps  # a template skips the first steps

    # 3. All versions, still as latents
    pipe.register_modules(transformer=ZImageTransformer2DModel.from_pretrained(folder, subfolder="transformer", torch_dtype=bf16, device_map="cuda"))
    tidy()
    say(stage="generating")
    latents = []
    for n in range(count):
        def progress(_pipe, step, _time, values):
            say(percent=min(99, 100 * (n * runs + step + 1) // (count * runs)))
            return values

        latents.append(pipe(prompt_embeds=embeds, width=size[0], height=size[1], num_inference_steps=steps, guidance_scale=0.0, output_type="latent",
                            generator=torch.Generator("cuda").manual_seed(SEED + n), callback_on_step_end=progress, **more).images)

    # 4. The pictures need the room of the transformer
    pipe.register_modules(transformer=None)
    tidy()
    pipe.vae.enable_tiling()  # only takes effect above 1024 pixels
    for n, latent in enumerate(latents):
        with torch.no_grad():
            image = pipe.vae.decode(latent.to(pipe.vae.dtype) / pipe.vae.config.scaling_factor + pipe.vae.config.shift_factor, return_dict=False)[0]
        name = "result.png" if count == 1 else f"result-{n + 1}.png"
        pipe.image_processor.postprocess(image, output_type="pil")[0].save(os.path.join(WORK, name))
        say(file=name, seed=SEED + n)


def moss_kept():
    """Like moss(), but the text encoder (4 GB) waits in RAM for the next prompt."""
    import gc
    import torch
    from moss_soundeffect_v2 import MossSoundEffectPipeline
    pipe = MossSoundEffectPipeline.from_pretrained(MODEL["modelPath"], torch_dtype=torch.bfloat16, device="cuda")
    engine = pipe.engine
    encoder, decode, encode = engine.text_encoder, engine.vae.decode, engine.prompter.encode_prompt

    def rest():
        encoder.to("cpu")
        gc.collect()
        torch.cuda.empty_cache()

    def job():
        secs, known = float(REQ["seconds"]), {}
        full = f"{REQ['text'].strip()} duration: {round(secs, 1):.1f}s"
        try:
            encoder.to("cuda")
            with torch.no_grad(), torch.autocast("cuda", dtype=torch.bfloat16):
                known[""] = encode("", positive=False, device=engine.device)
                known[full] = encode(full, positive=True, device=engine.device)
        finally:
            rest()
        engine.prompter.encode_prompt = lambda text, positive=True, device=None: known[text]
        engine.vae.decode = lambda z: decode(z[:, :, :int(secs * 50) + 12].float())
        moss_job(pipe)

    rest()
    return job


def zimage_kept():
    """The transformer stays on the card (12 GB). The text encoder (8 GB) stays in RAM and passes over the card layer by layer."""
    import gc
    import torch
    from accelerate import cpu_offload
    from diffusers import ZImageImg2ImgPipeline, ZImagePipeline, ZImageTransformer2DModel
    folder, bf16 = MODEL["modelPath"], torch.bfloat16

    def tidy():
        gc.collect()
        torch.cuda.empty_cache()

    # The largest part first: while it loads, its files need the RAM
    transformer = ZImageTransformer2DModel.from_pretrained(folder, subfolder="transformer", torch_dtype=bf16, device_map="cuda")
    tidy()
    pipe = ZImagePipeline.from_pretrained(folder, transformer=None, text_encoder=None, tokenizer=None, torch_dtype=bf16, device_map="cuda")
    pipe.register_modules(transformer=transformer)
    pipe.vae.enable_tiling()  # only takes effect above 1024 pixels
    texts = ZImagePipeline.from_pretrained(folder, transformer=None, vae=None, torch_dtype=bf16)
    cpu_offload(texts.text_encoder, execution_device=torch.device("cuda"))
    tidy()

    @contextlib.contextmanager
    def room():
        """The pictures need about 3 GB: a third of the transformer steps aside."""
        aside = list(transformer.layers)[:10]
        try:
            for layer in aside:
                layer.to("cpu")
            tidy()
            yield
        finally:
            tidy()
            for layer in aside:
                layer.to("cuda")

    def job():
        say(stage="generating")
        with torch.no_grad():
            embeds, _ = texts.encode_prompt(REQ["text"], device="cuda", do_classifier_free_guidance=False)
        embeds = [e.to("cuda") for e in embeds]
        count, size = max(1, int(REQ.get("count", 1))), (REQ["width"], REQ["height"])
        steps, more, draw = 9, {}, pipe
        if REQ["image"]:
            from PIL import Image, ImageOps
            with Image.open(os.path.join(WORK, REQ["image"])) as picture:
                picture = ImageOps.fit(ImageOps.exif_transpose(picture).convert("RGB"), size, Image.LANCZOS)
            with room(), torch.no_grad():
                known = pipe.vae.encode(pipe.image_processor.preprocess(picture, height=size[1], width=size[0]).to("cuda", bf16))
            draw = ZImageImg2ImgPipeline(scheduler=pipe.scheduler, vae=pipe.vae, text_encoder=None, tokenizer=None, transformer=transformer)
            steps, more = 16, {"image": picture, "strength": REQ["strength"]}
        runs = max(1, int(steps * REQ["strength"])) if more else steps
        encode = pipe.vae.encode
        latents = []
        try:
            if more:
                pipe.vae.encode = lambda _image: known
            for n in range(count):
                def progress(_pipe, step, _time, values):
                    say(percent=min(99, 100 * (n * runs + step + 1) // (count * runs)))
                    return values

                latents.append(draw(prompt_embeds=embeds, width=size[0], height=size[1], num_inference_steps=steps, guidance_scale=0.0, output_type="latent",
                                    generator=torch.Generator("cuda").manual_seed(SEED + n), callback_on_step_end=progress, **more).images)
        finally:
            pipe.vae.encode = encode
        with room():
            for n, latent in enumerate(latents):
                with torch.no_grad():
                    image = pipe.vae.decode(latent.to(pipe.vae.dtype) / pipe.vae.config.scaling_factor + pipe.vae.config.shift_factor, return_dict=False)[0]
                name = "result.png" if count == 1 else f"result-{n + 1}.png"
                pipe.image_processor.postprocess(image, output_type="pil")[0].save(os.path.join(WORK, name))
                del image
                say(file=name, seed=SEED + n)

    return job


def comfy_image():
    count = max(1, int(REQ.get("count", 1)))
    images = [REQ[k] for k in ("image", "endImage") if REQ.get(k)]
    comfyui([(image_graph(f"part{n + 1}", SEED + n, images), f"part{n + 1}", "result.png" if count == 1 else f"result-{n + 1}.png", SEED + n) for n in range(count)])


def comfy_image_kept():
    """ComfyUI keeps running and holds the model after the first job; its files come from its own folder."""
    folder, number = WORK, 0
    comfy = Comfy(folder)
    atexit.register(comfy.close)

    def job():
        nonlocal number
        number += 1
        count = max(1, int(REQ.get("count", 1)))
        say(stage="generating")
        images = []
        for key in ("image", "endImage"):  # ComfyUI only reads its own folder; a new name each time, or it would show the old picture
            if REQ.get(key):
                images.append(f"in{number}-{REQ[key]}")
                shutil.copy(os.path.join(WORK, REQ[key]), os.path.join(folder, images[-1]))
        comfy.run([(image_graph(f"job{number}-{n + 1}", SEED + n, images), f"job{number}-{n + 1}", "result.png" if count == 1 else f"result-{n + 1}.png", SEED + n)
                   for n in range(count)])

    return job


def wan():
    comfyui([(wan_graph("clip"), "clip", "result.mp4", SEED)])


def comfyui(jobs):
    """Runs the workflows one after the other in one ComfyUI. Each job: workflow, prefix of its file, final name, seed."""
    say(stage="starting")
    comfy = Comfy(WORK)
    try:
        say(stage="generating")
        comfy.run(jobs)
    finally:
        comfy.close()


class Comfy:
    def __init__(self, folder):
        # ComfyUI learns the folders of the files from here, so they may lie anywhere
        folders = {"diffusion_models": ["modelPath", "lowNoise"], "loras": ["loraHigh", "loraLow"], "text_encoders": ["textEncoder"], "vae": ["vae"]}
        lines = ["stykker:"]
        for kind, keys in folders.items():
            dirs = sorted({os.path.dirname(MODEL[k]).replace("\\", "/") for k in keys if MODEL[k]})
            if dirs:
                lines.append(f"  {kind}: |")
                lines += ["    " + d for d in dirs]
        paths = os.path.join(folder, "wan-paths.yaml" if MODEL["family"] == "wan-i2v" else "image-paths.yaml")  # the GPU list reads the kind from this name
        with open(paths, "w", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            port = s.getsockname()[1]
        self.folder, self.url = folder, f"http://127.0.0.1:{port}"
        self.log = open(os.path.join(folder, "comfyui.log"), "w", encoding="utf-8")
        self.process = subprocess.Popen([sys.executable, "main.py", "--listen", "127.0.0.1", "--port", str(port), "--disable-auto-launch",
                                         "--disable-api-nodes", "--extra-model-paths-config", paths, "--input-directory", folder,
                                         "--output-directory", folder, "--temp-directory", folder], cwd=MODEL["comfyDir"], stdout=self.log, stderr=self.log)
        try:
            for _ in range(180):
                self.alive()
                try:
                    self.call("/system_stats")
                    return
                except (OSError, ValueError):
                    time.sleep(1)
            raise RuntimeError("ComfyUI did not answer within 3 minutes.")
        except BaseException:
            self.close()
            raise

    def close(self):
        self.process.kill()
        self.log.close()

    def call(self, path, data=None):
        body = json.dumps(data).encode() if data is not None else None
        with urllib.request.urlopen(urllib.request.Request(self.url + path, body, {"Content-Type": "application/json"}), timeout=30) as r:
            return json.loads(r.read() or b"null")

    def alive(self):
        if self.process.poll() is not None:
            raise RuntimeError("ComfyUI ended early. See comfyui.log.")

    def run(self, jobs):
        for number, (graph, prefix, name, seed) in enumerate(jobs):
            if number:
                say(percent=100 * number // len(jobs))
            try:
                job = self.call("/prompt", {"prompt": graph})["prompt_id"]
            except urllib.error.HTTPError as e:
                raise RuntimeError("ComfyUI refused the job: " + e.read().decode("utf-8", "replace")[:1200])
            stopping = False
            while True:
                self.alive()
                try:
                    done = self.call("/history/" + job).get(job)
                except (OSError, ValueError):  # busy with the card, ask again
                    done = None
                status = (done or {}).get("status", {})
                if stopping and done:
                    raise Stopped()
                if status.get("status_str") == "error":
                    why = [m[1].get("exception_message", "") for m in status.get("messages", []) if m[0] == "execution_error"]
                    raise RuntimeError("ComfyUI: " + ("; ".join(why).strip() or "the job failed. See comfyui.log."))
                if status.get("completed"):
                    break
                try:
                    check_stop()
                except Stopped:  # wait until ComfyUI has really ended the job
                    if not stopping:
                        with contextlib.suppress(OSError, ValueError):
                            self.call("/interrupt", {})
                    stopping = True
                time.sleep(2 if not KEEP else 0.5)
            made = sorted(f for f in os.listdir(self.folder) if f.startswith(prefix + "_") and f.endswith(os.path.splitext(name)[1]))
            if not made:
                raise RuntimeError("ComfyUI finished without a file.")
            shutil.move(os.path.join(self.folder, made[-1]), os.path.join(WORK, name))
            say(file=name, seed=seed)


def explain(e):
    import traceback
    traceback.print_exc()
    sys.stderr.flush()
    text = f"{type(e).__name__}: {e}" if not isinstance(e, RuntimeError) else str(e)
    # Libraries often hide the real reason behind "Could not import module ...": name the first one, too
    first = e
    while first.__cause__ or (first.__context__ and not first.__suppress_context__):
        first = first.__cause__ or first.__context__
    if first is not e and str(first) and str(first) not in text:
        text += f" (cause: {type(first).__name__}: {first})"
    return text


def keep():
    """Loads once and then does one job after the other. Stopped or failed jobs leave the model loaded."""
    global WORK, REQ, SEED
    home = WORK
    say(stage="loading")
    job = {"moss-sound": moss_kept, "qwen-voice-design": qwen, "qwen-voice-clone": qwen, "z-image": zimage_kept, "ming-image": comfy_image_kept,
           "qwen-image": comfy_image_kept}[MODEL["family"]]()
    say(loaded=True)
    while True:
        line = sys.stdin.buffer.readline()
        if not line:
            return
        path = line.decode("utf-8").strip()
        if not path:
            continue
        end = {"done": True}
        try:
            WORK = os.path.dirname(path)
            with open(path, encoding="utf-8") as fh:
                REQ = json.load(fh)["request"]
            SEED = int(REQ["seed"])
            job()
        except Stopped:
            pass
        except Exception as e:
            end["error"] = explain(e)
        WORK = home
        if "torch" in sys.modules:
            import gc
            gc.collect()
            sys.modules["torch"].cuda.empty_cache()
        say(**end)
        old_thumbs()


try:
    if KEEP:
        keep()
    else:
        {"moss-sound": moss, "qwen-voice-design": qwen, "qwen-voice-clone": qwen, "wan-i2v": wan,
         "z-image": zimage, "ming-image": comfy_image, "qwen-image": comfy_image}[MODEL["family"]]()
        old_thumbs()
except Exception as e:
    say(error=explain(e))
    sys.exit(1)

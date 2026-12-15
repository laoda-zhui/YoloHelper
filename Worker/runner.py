import argparse
import ast
import csv
import time
from contextlib import ExitStack, nullcontext
import json
import math
import os
import hashlib
import shutil
from http.client import HTTPException
import sys
from pathlib import Path
from urllib.request import Request, urlopen

os.environ['ULTRALYTICS_SAFE_LOAD'] = '1'
os.environ['YOLO_AUTOINSTALL'] = 'false'

import torch
from PIL import Image, ImageDraw, ImageFont, ImageOps
from ultralytics import YOLO, settings
from ultralytics.nn import tasks

from auto_annotation import add_arguments as add_annotation_arguments
from auto_annotation import prepare_annotation
from auto_annotation import run as annotate
from auto_annotation import translate


TASK_SUFFIX = {'detect': '', 'segment': '-seg', 'pose': '-pose', 'obb': '-obb'}
COLORS = ['#38BDF8', '#A3E635', '#FBBF24', '#F472B6', '#C4B5FD', '#2DD4BF', '#FB923C']
EVENT_PREFIX = 'YOLO_STUDIO_EVENT '


def emit(kind, **values):
    print(EVENT_PREFIX + json.dumps({'kind': kind, **values}, ensure_ascii=False), flush=True)


def cached_weight(task, size, cache):
    filename = f'yolov8{size}{TASK_SUFFIX[task]}.pt'
    expected = json.loads((Path(__file__).resolve().parent.parent / 'YoloHelper.weights.json').read_text(encoding='utf-8'))[filename]
    cache.mkdir(parents=True, exist_ok=True)
    weight = cache / filename

    def verified(path):
        if not path.is_file():
            return False
        digest = hashlib.sha256()
        with path.open('rb') as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b''):
                digest.update(chunk)
        return digest.hexdigest() == expected

    if verified(weight):
        return weight
    if weight.exists():
        emit('state', message=translate(f'{weight} 与官方权重不符，保留原文件。',
                                        f'{weight} differs from the official weights. Keeping the original.'))
        weight = cache / 'v8.4.0' / filename
        weight.parent.mkdir(exist_ok=True)
        if verified(weight):
            return weight
    bundled = cache / "bundled" / filename
    if verified(bundled):
        emit('state', message=translate(f'使用内置权重 {filename}', f'Using bundled weights {filename}'))
        return bundled

    official = f'https://github.com/ultralytics/assets/releases/download/v8.4.0/{filename}'
    download = weight.with_suffix('.pt.part')
    for source, url in [('GitHub', official), ('gh-proxy.org', 'https://gh-proxy.org/' + official)]:
        emit('state', message=translate(f'正在下载 {filename} · {source}', f'Downloading {filename} · {source}'))
        try:
            with urlopen(Request(url, headers={'User-Agent': 'YoloHelper'}), timeout=20) as response:
                total = int(response.headers.get('Content-Length') or 0)
                received, last = 0, 0
                with download.open('wb') as output:
                    while chunk := response.read(512 * 1024):
                        received += len(chunk)
                        if received > 256 * 1024 * 1024:
                            raise ValueError(translate('文件过大', 'Unexpected file size'))
                        output.write(chunk)
                        step = received * 10 // total if total else received // (5 * 1024 * 1024)
                        if step > last:
                            last = step
                            progress = f'{step * 10}%' if total else f'{received / 1048576:.1f} MiB'
                            emit('state', message=f'{filename} · {progress}')
            if not verified(download):
                raise ValueError(translate('权重 SHA-256 校验失败', 'Weight SHA-256 mismatch'))
            os.replace(download, weight)
            return weight
        except (OSError, HTTPException, ValueError) as error:
            emit('state', message=f'{source} · {error}')
        finally:
            download.unlink(missing_ok=True)
    raise SystemExit(translate(
        f'无法下载或校验 {filename}。请检查网络，或将官方文件放到 {weight} 后重新训练。下载地址 {official}',
        f'Could not download or verify {filename}. Check your connection or save the official file to {weight} and retry. {official}'))


def augmentation_options(args):
    options = {}
    if args.augmentation:
        values = json.loads(args.augmentation)
        limits = dict(degrees=180, translate=0.5, scale=0.9, fliplr=1, flipud=1,
                      hsv_h=0.1, hsv_s=1, hsv_v=1, mosaic=1, mixup=1)
        if not isinstance(values, dict) or values.keys() != limits.keys() or any(
                type(v) not in (float, int) or not 0 <= v <= limits[k] for k, v in values.items()):
            raise ValueError(translate('数据增强参数超出范围。', 'Invalid augmentation settings.'))
        # Explicit profiles use only the selected transforms, even with Albumentations installed.
        options.update(values, augmentations=[], close_mosaic=0)
    if args.custom_pose:
        options.update(flipud=0.0, fliplr=0.0)
    return options


def train(args):
    options = augmentation_options(args)
    emit('state', message=translate('数据增强', 'Augmentation') + ' · ' +
         (translate('YOLO 默认', 'YOLO defaults') if not args.augmentation else '') +
         ' '.join(f'{k}={v}' for k, v in options.items()))
    last = args.output / 'weights' / 'last.pt'
    backup = last.with_name('resume.pt')
    weight = last if args.resume else args.initial or cached_weight(args.task, args.size, args.cache)
    try:
        model = load_model(weight)
    except Exception:
        if not args.resume or not backup.exists():
            raise
        emit('state', message=translate('正在读取上一份完整断点。', 'Reading previous complete checkpoint.'))
        model = load_model(backup)
    if model.task != args.task:
        raise ValueError(translate('所选权重与项目任务类型不匹配。', 'The selected weights do not match this task.'))
    if args.resume:
        epoch = model.ckpt.get('epoch', -1)
        if not 0 <= epoch < args.epochs - 1 or not model.ckpt.get('optimizer'):
            raise ValueError(translate('断点已完成或缺少优化器，无法续训。可用已有权重新建训练。',
                                       'Completed checkpoint or missing optimizer. Start a new run from weights.'))
        if Path(model.ckpt['train_args']['save_dir']).resolve() != args.output.resolve():
            raise ValueError(translate('断点目录已移动，请从权重新建训练。', 'Checkpoint moved. Start a new run from weights.'))
        emit('state', message=translate(f'恢复优化器并从第 {epoch + 2} 轮继续。', f'Resuming optimizer at epoch {epoch + 2}.'))
    elif args.initial:
        emit('state', message=translate(f'从已有权重开始新训练 · {weight}', f'Starting a new run from {weight}'))
    pending_epoch = None
    last_done = 0

    def begin_epoch(trainer):
        nonlocal pending_epoch
        pending_epoch = trainer.epoch + 1
        if args.resume and (trainer.start_epoch != epoch + 1 or not trainer.optimizer.state):
            raise RuntimeError(translate('无法恢复原轮次或优化器状态。', 'Epoch or optimizer state was not restored.'))

    def report_epoch(trainer):
        nonlocal pending_epoch, last_done
        # Final best.pt revalidation also fires this callback.
        done = pending_epoch
        if done is None:
            return
        pending_epoch = None
        last_done = done
        if done < args.epochs and last.is_file():
            temporary = backup.with_suffix('.tmp')
            shutil.copyfile(last, temporary)
            os.replace(temporary, backup)
        seconds = getattr(trainer, 'epoch_time', None) or 0
        emit('epoch', done=done, total=args.epochs, seconds=seconds if math.isfinite(seconds) else 0)

    model.add_callback('on_train_epoch_start', begin_epoch)
    model.add_callback('on_fit_epoch_end', report_epoch)
    model.train(data=str(args.data), epochs=args.epochs, imgsz=args.imgsz, batch=args.batch,
                patience=args.patience, optimizer=args.optimizer, lr0=args.lr, resume=args.resume,
                device=args.device, workers=0, seed=42, project=str(args.output.parent),
                name=args.output.name, exist_ok=True, **options)
    best = args.output / 'weights' / 'best.pt'
    if not best.is_file():
        raise RuntimeError(translate('训练结束后未找到 best.pt', 'Training finished without producing best.pt.'))
    # The trainer revalidates best.pt after the last epoch without writing that row to results.csv.
    best_metrics = {key: float(value) for key, value in (model.trainer.metrics or {}).items()
                    if key.startswith('metrics/') and math.isfinite(value)}
    backup.unlink(missing_ok=True)
    emit('complete', output=str(best), bestMetrics=best_metrics or None,
         scale=model.model.yaml.get('scale') or '', completed=last_done)


def get_font(size):
    windows_fonts = Path(os.environ.get('WINDIR', r'C:\Windows')) / 'Fonts'
    for name in ('msyh.ttc', 'Deng.ttf', 'arial.ttf'):
        font = windows_fonts / name
        if font.is_file():
            return ImageFont.truetype(str(font), size)
    return ImageFont.load_default()


def render(result, image, model, class_names=None, style=None):
    draw = ImageDraw.Draw(image)
    line_width = getattr(style, "width", 0) or max(2, round(min(image.size) / 270))
    font = get_font(getattr(style, "font", 0) or max(12, line_width * 4))
    class_names = result.names if class_names is None else class_names

    def draw_label(anchor, value, color):
        box = draw.textbbox((0, 0), value, font=font)
        width, height = box[2] - box[0] + 8, box[3] - box[1] + 6
        x = max(0, min(int(anchor[0]), image.width - width))
        y = max(0, min(int(anchor[1]) - height, image.height - height))
        draw.rectangle((x, y, x + width, y + height), fill=color)
        draw.text((x + 4 - box[0], y + 3 - box[1]), value, fill='#111827', font=font)

    def draw_class_label(anchor, class_id, score, color):
        if (name := class_names.get(int(class_id))) is not None:
            draw_label(anchor, f'{name} {score:.2f}', color)

    if result.obb is not None:
        for points, score, class_id in zip(result.obb.xyxyxyxy.tolist(), result.obb.conf.tolist(), result.obb.cls.tolist()):
            corners = [tuple(point) for point in points]
            color = getattr(style, "color", None) or COLORS[int(class_id) % len(COLORS)]
            draw.line(corners + [corners[0]], fill=color, width=line_width, joint='curve')
            draw_class_label(min(corners, key=lambda point: point[1]), class_id, score, color)
        return len(result.obb)

    if result.boxes is None:
        return 0
    masks = result.masks.xy if result.masks is not None else None
    points = result.keypoints.xy.tolist() if result.keypoints is not None else None
    confidence = result.keypoints.conf.tolist() if result.keypoints is not None and result.keypoints.conf is not None else None
    keypoint_names = getattr(model.model, 'kpt_names', None) or {}

    for index, (box, score, class_id) in enumerate(zip(result.boxes.xyxy.tolist(), result.boxes.conf.tolist(), result.boxes.cls.tolist())):
        color = getattr(style, "color", None) or COLORS[int(class_id) % len(COLORS)]
        if masks is not None and len(masks[index]) >= 3:
            polygon = [tuple(vertex) for vertex in masks[index]]
            draw.line(polygon + [polygon[0]], fill=color, width=line_width, joint='curve')
        else:
            draw.rectangle(box, outline=color, width=line_width)
        draw_class_label(box[:2], class_id, score, color)
        if points is not None:
            names = keypoint_names.get(int(class_id), keypoint_names.get(str(int(class_id)), [])) if isinstance(keypoint_names, dict) else keypoint_names
            for number, (x, y) in enumerate(points[index]):
                if confidence is not None and confidence[index][number] < 0.5:
                    continue
                radius = line_width + 1
                draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=color, outline='#111827')
                label = str(names[number]) if names and number < len(names) else str(number + 1)
                draw.text((x + radius + 1, y), label, font=font, fill=color, stroke_width=1, stroke_fill='#111827')
    return len(result.boxes)


def load_onnx(path, yolo, tasks):
    import onnxruntime as ort
    session = ort.InferenceSession(str(path), providers=['CPUExecutionProvider'])
    meta = session.get_modelmeta().custom_metadata_map
    shape = session.get_inputs()[0].shape
    del session
    task = meta.get('task')
    if task not in tasks or not meta.get('names') or isinstance(shape[0], int) and shape[0] != 1:
        raise ValueError(translate('请选择带任务与类别信息、批量为 1 的 Ultralytics ONNX 模型。',
                                   'Choose a batch-1 Ultralytics ONNX export with task and class metadata.'))
    names = ast.literal_eval(meta['names'])
    model = yolo(str(path), task=task)
    model.export_names = {int(k): str(v) for k, v in names.items()}
    return model


class Report(ExitStack):
    """Stream one JSON object per input, plus flat, tabular detection rows."""
    def __init__(self, folder):
        super().__init__()
        self.folder = folder

    def __enter__(self):
        def opened(ext, encoding='utf-8'):
            return self.enter_context((self.folder / f'results.{ext}').open('w', encoding=encoding, newline=''))
        try:
            self.data = opened('json')
            self.data.write('[')
            self.first = True
            self.tables = [csv.writer(opened('csv', 'utf-8-sig')), csv.writer(opened('txt'), delimiter='\t')]
            for table in self.tables:
                table.writerow(['source', 'frame', 'class_id', 'name', 'confidence', 'x1', 'y1', 'x2', 'y2'])
            return self
        except Exception:
            self.close()
            raise

    def add(self, source, frame, result):
        def safe(text):
            return "'" + text if text.lstrip().startswith(('=', '+', '-', '@')) else text
        objects = result.obb if result.obb is not None else result.boxes
        detections = []
        if objects is not None:
            for label, score, box in zip(objects.cls.tolist(), objects.conf.tolist(), objects.xyxy.tolist()):
                name = str(result.names[int(label)])
                detections.append(dict(class_id=int(label), name=name, confidence=score, xyxy=box))
                for table in self.tables:
                    table.writerow([safe(source), frame, int(label), safe(name), score, *box])
        if not self.first:
            self.data.write(',\n')
        self.first = False
        json.dump(dict(source=source, frame=frame, detections=detections), self.data, ensure_ascii=False)

    def __exit__(self, *exc):
        try:
            self.data.write(']\n')
        finally:
            super().__exit__(*exc)


def process_media(args, model, render, emit):
    import cv2
    import numpy as np
    source, output = args.image, args.output
    capture = writer = None
    count = processed = skipped = 0
    last = 0
    try:
        if source.is_dir():
            paths = sorted(p for p in source.iterdir() if p.is_file() and
                           p.suffix.lower() in {'.jpg', '.jpeg', '.png', '.bmp', '.webp', '.tif', '.tiff'})
            total = len(paths)
        else:
            capture = cv2.VideoCapture(str(source))
            if not capture.isOpened() and not str(source).isascii():
                capture.release()
                local = args.model.parent / ('input' + source.suffix)
                shutil.copyfile(source, local)
                capture = cv2.VideoCapture(str(local))
            total = max(0, int(capture.get(cv2.CAP_PROP_FRAME_COUNT)))
            fps = capture.get(cv2.CAP_PROP_FPS)
            if not capture.isOpened() or not math.isfinite(fps) or fps <= 0:
                raise ValueError(translate('无法读取视频或帧率。', 'Cannot read video or frame rate.'))
        with (Report(output) if args.save else nullcontext()) as report:
            while True:
                index = processed + skipped
                if capture is not None:
                    ok, bgr = capture.read()
                    if not ok:
                        break
                    name = source.name
                    image = Image.fromarray(cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
                    if args.save and writer is None:
                        writer = cv2.VideoWriter(str(output / 'result.mp4'), cv2.VideoWriter_fourcc(*'mp4v'), fps, image.size)
                        if not writer.isOpened():
                            raise IOError(translate('无法写入 MP4 视频。', 'Cannot encode MP4 video.'))
                else:
                    if index >= total:
                        break
                    name = paths[index].name
                    try:
                        with Image.open(paths[index]) as photo:
                            image = ImageOps.exif_transpose(photo).convert('RGB')
                    except (OSError, ValueError, ImportError, Image.DecompressionBombError):
                        if args.save:
                            with (output / 'skipped.txt').open('a', encoding='utf-8') as log:
                                log.write(name + '\n')
                        skipped += 1
                        continue
                result = model.predict(image, device=args.device, conf=args.confidence, verbose=False)[0].cpu()
                if report is not None:
                    report.add(name, index + 1, result)
                count += render(result, image, model, style=args)
                if writer is not None:
                    writer.write(cv2.cvtColor(np.asarray(image), cv2.COLOR_RGB2BGR))
                elif args.save:
                    image.save(output / f'{index + 1:06d}.jpg', quality=94)
                processed += 1
                if time.monotonic() - last > 0.25:
                    emit('epoch', done=index + 1, total=total)
                    last = time.monotonic()
        if capture is not None and processed and total > processed:
            raise IOError(translate(f'视频提前中断，仅读取 {processed}/{total} 帧。', f'Video ended early at {processed}/{total} frames.'))
        if not processed:
            raise ValueError(translate('没有可读取的图片或视频帧。', 'No readable images or video frames.'))
        image.save(output / 'preview.png')
    finally:
        if capture is not None:
            capture.release()
        if writer is not None:
            writer.release()
    if writer is not None:
        check = cv2.VideoCapture(str(output / 'result.mp4'))
        try:
            if not check.read()[0] or int(check.get(cv2.CAP_PROP_FRAME_COUNT)) != processed:
                raise IOError(translate('输出视频校验失败，请检查磁盘空间。', 'Video verification failed. Check available disk space.'))
        finally:
            check.release()
    emit('complete', count=count, processed=processed, skipped=skipped, total=total)


def load_model(path):
    if path.suffix.lower() == '.onnx' and path.is_file():
        return load_onnx(path, YOLO, TASK_SUFFIX)
    if path.suffix.lower() != '.pt' or not path.is_file():
        raise ValueError(translate('请选择存在的 Ultralytics .pt 文件', 'Select an existing Ultralytics .pt file.'))
    model = YOLO(str(path))
    if model.task not in TASK_SUFFIX:
        raise ValueError(translate('模型类型不受支持。请选择检测、分割、关键点或旋转框权重。',
                                   'Choose a supported model for detection, segmentation, keypoints, or oriented boxes.'))

    return model


def checkpoint_class_names(model):
    if hasattr(model, 'export_names'):
        return model.export_names, None
    # YOLO.names can create fallback labels through AutoBackend when metadata is missing.
    module = getattr(model.model, 'module', model.model)
    layers = getattr(module, 'model', None)
    count = None
    if isinstance(layers, (torch.nn.Sequential, torch.nn.ModuleList)) and len(layers):
        count = getattr(layers[-1], 'nc', None)
    count = count if isinstance(count, int) and count > 0 else None
    names = getattr(module, 'names', None)
    if isinstance(names, (list, tuple)):
        names = dict(enumerate(names))
    if not isinstance(names, dict):
        return {}, count
    by_id = {}
    for key, name in names.items():
        index = str(key)
        if not isinstance(name, str) or not name.strip() or not index.isascii() or not index.isdecimal():
            continue
        class_id = int(index)
        if count is None or class_id < count:
            by_id[class_id] = name
    return dict(sorted(by_id.items())), count


def predict(args, model=None):
    if model is None:
        model = load_model(args.model)
    with Image.open(args.image) as source:
        image = ImageOps.exif_transpose(source).convert('RGB')
    milliseconds = None
    if args.benchmark:
        import statistics
        options = dict(device=args.device, imgsz=640, conf=0.25, iou=0.7, half=False, verbose=False)
        model.predict(source=image, **options)
        timings = []
        for _ in range(5):
            result = model.predict(source=image, **options)[0].cpu()
            timings.append(float(result.speed['inference']))
        milliseconds = statistics.median(timings)
    else:
        result = model.predict(source=image, device=args.device, conf=args.confidence, verbose=False)[0].cpu()
    if args.report:
        with Report(args.output.parent) as report:
            report.add(args.report, 1, result)
    count = render(result, image, model, style=args)
    image.save(args.output, 'PNG')
    emit('complete', output=str(args.output), task=model.task, count=count, milliseconds=milliseconds)


def live(args):
    if not 0 <= args.confidence <= 1:
        raise ValueError(translate('置信度必须在 0 到 1 之间。', 'Confidence must be between 0 and 1.'))
    model = load_model(args.model)
    names, count = checkpoint_class_names(model)
    if count is not None:
        # The backend needs one entry per output class for postprocessing. Keep these names internal.
        module = getattr(model.model, 'module', model.model)
        module.names = {index: names.get(index, str(index)) for index in range(count)}
    emit('ready', names=list(names.values()))
    for request in sys.stdin:
        if request.strip() != 'frame':
            break
        with Image.open(args.image) as source:
            image = source.convert('RGB')
        result = model.predict(source=image, device=args.device, imgsz=640, conf=args.confidence,
                               max_det=100, verbose=False)[0].cpu()
        objects = result.obb if result.obb is not None else result.boxes
        hits = []
        if objects is not None:
            centers = objects.xywhr[:, :2] if result.obb is not None else objects.xywh[:, :2]
            for (x, y), score, class_id in zip(centers.tolist(), objects.conf.tolist(), objects.cls.tolist()):
                hits.append({'name': names.get(int(class_id)), 'score': score,
                             'x': x / image.width, 'y': y / image.height})
        render(result, image, model, names, args)
        image.save(args.output, 'JPEG', quality=85)
        emit('frame', hits=hits, ms=float(result.speed['inference']))


def export_onnx(args):
    import onnx

    model = load_model(args.model)
    exported = Path(model.export(format='onnx', imgsz=640, opset=17, simplify=False, device='cpu'))
    graph = onnx.load(str(exported), load_external_data=False)
    if any(onnx.external_data_helper.uses_external_data(tensor) for tensor in onnx.external_data_helper._get_all_tensors(graph)):
        raise RuntimeError(translate('导出的 ONNX 包含外部权重文件。', 'The exported ONNX uses external weight files.'))
    onnx.checker.check_model(graph)
    if exported != args.output:
        exported.replace(args.output)
    emit('complete', output=str(args.output))


def batch_labels(args):
    from auto_annotation import from_yolo
    paths = json.loads(args.manifest.read_text(encoding='utf-8-sig'))
    model = YOLO(str(args.model))
    for index, path in enumerate(paths):
        with Image.open(path) as source:
            image = source.convert('RGB')
        shapes = from_yolo(args, image, model)
        if shapes:
            data = dict(width=image.width, height=image.height, shapes=shapes)
            (args.folder / f'{index}.json').write_text(json.dumps(data, allow_nan=False), encoding='utf-8')
        emit('epoch', done=index + 1, total=len(paths))
    emit('complete', count=len(paths))


def extract_frames(args):
    import cv2
    video = cv2.VideoCapture(str(args.video))
    try:
        fps = video.get(cv2.CAP_PROP_FPS)
        if not video.isOpened() or (args.seconds and not (math.isfinite(fps) and fps > 0)):
            raise ValueError(translate('无法打开视频或读取帧率。', 'Could not open video or read frame rate.'))
        step = max(1, args.interval * fps if args.seconds else args.interval)
        index = count = 0
        while count < args.limit and video.grab():
            if index == round(count * step):
                ok, frame = video.retrieve()
                if not ok:
                    raise ValueError(translate('视频解码失败', 'Frame decoding failed'))
                ok, encoded = cv2.imencode('.png', frame)
                if not ok:
                    raise ValueError(translate('图片编码失败', 'Frame encoding failed'))
                (args.folder / f'frame-{index:09d}.png').write_bytes(encoded.tobytes())
                count += 1
                emit('epoch', done=count, total=args.limit)
            index += 1
        if not count:
            raise ValueError(translate('没有读到视频帧', 'No readable video frames'))
        emit('complete', count=count)
    finally:
        video.release()


def main():
    if not hasattr(torch.serialization, 'get_unsafe_globals_in_checkpoint') or not tasks._SafeLoad.SUPPORTED:
        raise RuntimeError(translate('受限权重加载需要 PyTorch 2.6 或以上版本。请重新部署环境。',
                                     'Restricted weight loading requires PyTorch 2.6 or later. Deploy the environment again.'))
    settings.update({'sync': False})
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(dest='command', required=True)
    training = commands.add_parser('train')
    training.add_argument('--task', choices=TASK_SUFFIX, required=True)
    training.add_argument('--size', choices=tuple('nsmlx'), required=True)
    training.add_argument('--cache', type=Path, required=True)
    training.add_argument('--data', type=Path, required=True)
    training.add_argument('--epochs', type=int, required=True)
    training.add_argument('--imgsz', type=int, required=True)
    training.add_argument('--batch', type=int, required=True)
    training.add_argument('--augmentation')
    training.add_argument('--initial', type=Path)
    training.add_argument('--resume', action='store_true')
    training.add_argument('--patience', type=int, default=100)
    training.add_argument('--optimizer', choices=['auto', 'SGD', 'Adam', 'AdamW'], default='auto')
    training.add_argument('--lr', type=float, default=0.01)
    training.add_argument('--custom-pose', action='store_true')
    inference = commands.add_parser('predict')
    inference.add_argument('--benchmark', action='store_true')
    inference.add_argument('--model', type=Path, required=True)
    inference.add_argument('--image', type=Path, required=True)
    classes = commands.add_parser('classes')
    classes.add_argument('--model', type=Path, required=True)
    add_annotation_arguments(commands.add_parser('annotate'), TASK_SUFFIX)
    commands.add_parser('prepare-annotation')
    commands.add_parser('gesture-session')
    session = commands.add_parser('image-session')
    session.add_argument('--model', type=Path, required=True)
    session.add_argument('--device', required=True)
    realtime = commands.add_parser('live')
    realtime.add_argument('--model', type=Path, required=True)
    realtime.add_argument('--image', type=Path, required=True)
    inference.add_argument('--report')
    media = commands.add_parser('media')
    media.add_argument('--save', action='store_true')
    media.add_argument('--model', type=Path, required=True)
    media.add_argument('--image', type=Path, required=True)
    for command in (inference, realtime, media):
        command.add_argument('--confidence', type=float, default=0.25)
        command.add_argument('--color')
        command.add_argument('--width', type=int, default=0)
        command.add_argument('--font', type=int, default=0)
    export = commands.add_parser('export-onnx')
    export.add_argument('--model', type=Path, required=True)
    export.add_argument('--output', type=Path, required=True)
    for command in (training, inference, realtime, media):
        command.add_argument('--device', required=True)
        command.add_argument('--output', type=Path, required=True)
    batch = commands.add_parser('batch-labels')
    batch.add_argument('--model', type=Path, required=True)
    batch.add_argument('--manifest', type=Path, required=True)
    batch.add_argument('--folder', type=Path, required=True)
    batch.add_argument('--task', required=True)
    batch.add_argument('--device', required=True)
    batch.add_argument('--confidence', type=float, required=True)
    video = commands.add_parser('frames')
    video.add_argument('--video', type=Path, required=True)
    video.add_argument('--folder', type=Path, required=True)
    video.add_argument('--interval', type=float, required=True)
    video.add_argument('--limit', type=int, required=True)
    video.add_argument('--seconds', action='store_true')
    args = parser.parse_args()
    if args.command == 'image-session':
        model = load_model(args.model)
        emit('complete')
        for line in sys.stdin:
            request = parser.parse_args(json.loads(line))
            if request.command != 'predict':
                raise ValueError('Expected image request')
            request.device = args.device
            predict(request, model)
        return
    if args.command == 'gesture-session':
        from auto_annotation import serve
        return serve(parser, emit)
    if args.command == 'batch-labels':
        return batch_labels(args)
    if args.command == 'frames':
        return extract_frames(args)
    if args.command == 'train':
        train(args)
    elif args.command == 'predict':
        predict(args)
    elif args.command == 'media':
        process_media(args, load_model(args.model), render, emit)
    elif args.command == 'classes':
        model = load_model(args.model)
        names, _ = checkpoint_class_names(model)
        train_args = (getattr(model, 'ckpt', None) or {}).get('train_args')
        data = train_args.get('data') if isinstance(train_args, dict) else None
        dataset = Path(data.replace('\\', '/')).name if isinstance(data, str) else None
        emit('complete', names=list(names.values()), dataset=dataset)
    elif args.command == 'live':
        live(args)
    elif args.command == 'export-onnx':
        export_onnx(args)
    elif args.command == 'prepare-annotation':
        prepare_annotation(emit)
    else:
        annotate(args, emit)


if __name__ == '__main__':
    main()

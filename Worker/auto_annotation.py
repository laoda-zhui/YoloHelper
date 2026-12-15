import json
import os
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageOps
from ultralytics import YOLO
from ultralytics.utils import ops


DETECTOR = 'yoloworld:latest'
SEGMENTER = 'efficientsam:10m'
MAX_SHAPES = 100
MAX_STROKE_POINTS = 64
MAX_STROKE_BYTES = 16 * 1024
CHINESE = os.environ.get('YOLOHELPER_LANGUAGE', 'zh') == 'zh'


def translate(zh, en):
    return zh if CHINESE else en


def add_arguments(command, tasks):
    command.add_argument('--task', choices=tasks, required=True)
    command.add_argument('--image', type=Path, required=True)
    command.add_argument('--output', type=Path, required=True)
    command.add_argument('--confidence', type=float, required=True)
    command.add_argument('--device', required=True)
    source = command.add_mutually_exclusive_group(required=True)
    source.add_argument('--model', type=Path)
    source.add_argument('--prompt')
    source.add_argument('--box', type=float, nargs=4, metavar=('X1', 'Y1', 'X2', 'Y2'))
    source.add_argument('--stroke', type=Path)
    command.add_argument('--label')
    command.add_argument('--offline-model', action='store_true')


def prompt_classes(value):
    classes = {}
    for entry in value.replace('，', ',').replace('\n', ',').split(','):
        entry = entry.strip()
        if not entry:
            continue
        name, separator, text = entry.partition('=')
        name = name.strip()
        text = text.strip() if separator else name
        if not text or not name or len(text) > 80 or len(name) > 80:
            raise ValueError(translate('每组类别和提示词需要 1–80 个字符，例如 杯子=cup。',
                                       'Use 1–80 characters for each class and prompt, for example mug=cup.'))
        key = text.casefold()
        if key in classes:
            raise ValueError(translate(f'提示词重复：{text}', f'Duplicate prompt: {text}'))
        classes[key] = (text, name)
    if not 1 <= len(classes) <= 30:
        raise ValueError(translate('请输入 1–30 个用逗号分隔的类别，例如 杯子=cup,手机=cell phone。',
                                   'Enter 1–30 comma-separated classes, for example mug=cup,phone=cell phone.'))
    return classes


def shape(name, score, points, keypoints=None, keypoint_names=None):
    return {
        'className': str(name), 'score': float(score), 'points': points,
        'keypoints': keypoints or [], 'keypointNames': keypoint_names or [],
    }


def rectangle(box, size):
    points = np.asarray(box, dtype=float).reshape(2, 2)
    if not np.isfinite(points).all():
        return None
    points = np.clip(points, (0, 0), size)
    if (points[1] - points[0] < 1).any():
        return None
    return points.tolist()


def oriented_rectangle(points, size):
    corners = np.asarray(points, dtype=float)
    if not np.isfinite(corners).all():
        return None
    center = corners.mean(axis=0)
    if ((center <= 0) | (center >= size)).any():
        return None
    offsets = corners - center
    if min(np.linalg.norm(corners[1] - corners[0]), np.linalg.norm(corners[2] - corners[1])) < 1:
        return None
    # Uniformly shrink edge-clipped predictions to keep their right angles.
    scale = 1.0
    for axis, limit in enumerate(size):
        scale = min(scale, center[axis] / -offsets[:, axis].min(), (limit - center[axis]) / offsets[:, axis].max())
    fitted = corners if scale == 1 else center + offsets * scale
    if min(np.linalg.norm(fitted[1] - fitted[0]), np.linalg.norm(fitted[2] - fitted[1])) < 1:
        return None
    return fitted.tolist()


def largest_contour(mask):
    contours, _ = cv2.findContours(np.asarray(mask, dtype=np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        return None
    contour = max(contours, key=cv2.contourArea)
    if cv2.contourArea(contour) < 1:
        return None
    perimeter = cv2.arcLength(contour, True)
    for error in (0.0015, 0.003, 0.006, 0.012):
        simplified = cv2.approxPolyDP(contour, max(0.7, error * perimeter), True).reshape(-1, 2)
        if 3 <= len(simplified) <= 160 and len(np.unique(simplified, axis=0)) == len(simplified):
            return simplified.astype(float)
    hull = cv2.convexHull(contour).reshape(-1, 2)
    return hull.astype(float) if len(hull) >= 3 else None


def pose_names(model, class_id):
    names = getattr(model.model, 'kpt_names', None) or {}
    if isinstance(names, dict):
        names = names.get(class_id, names.get(str(class_id), []))
    return [str(name) for name in names] if isinstance(names, (list, tuple)) else []


def pose_points(raw, bounds):
    points = []
    (left, top), (right, bottom) = bounds
    for point in raw:
        x, y = point[:2]
        if (len(point) == 2 or point[2] >= 0.5) and left <= x <= right and top <= y <= bottom:
            points.append([x, y, 2])
        else:
            points.append([0, 0, 0])
    return points


def from_yolo(args, image, model=None):
    if args.model.suffix.lower() != '.pt' or not args.model.is_file():
        raise ValueError(translate('请选择存在的 Ultralytics .pt 权重。', 'Select an existing Ultralytics .pt weights file.'))
    if model is None:
        model = YOLO(str(args.model))
    if model.task != args.task:
        raise ValueError(translate(f'权重任务为 {model.task}，当前项目任务为 {args.task}。请选择同类任务的权重。',
                                   f'These weights are for {model.task}. Choose weights for the project task, {args.task}.'))
    result = model.predict(source=image, device=args.device, conf=args.confidence, max_det=MAX_SHAPES, verbose=False)[0].cpu()
    shapes = []
    if args.task == 'obb':
        if result.obb is not None:
            for corners, score, class_index in zip(result.obb.xyxyxyxy.tolist(), result.obb.conf.tolist(), result.obb.cls.tolist()):
                points = oriented_rectangle(corners, image.size)
                if points:
                    shapes.append(shape(result.names[int(class_index)], score, points))
        return shapes
    if result.boxes is None:
        return shapes
    boxes = result.boxes
    keypoints = result.keypoints.data.tolist() if result.keypoints is not None else None
    masks = result.masks.data.numpy() if result.masks is not None else None
    for i, (box, score, class_index) in enumerate(zip(boxes.xyxy.tolist(), boxes.conf.tolist(), boxes.cls.tolist())):
        class_id = int(class_index)
        points = rectangle(box, image.size)
        if points is None:
            continue
        if args.task == 'segment':
            contour = None if masks is None else largest_contour(masks[i])
            if contour is None:
                continue
            points = ops.scale_coords(masks.shape[1:], contour, result.orig_shape).tolist()
        if args.task == 'pose':
            landmarks = [] if keypoints is None else pose_points(keypoints[i], points)
            if any(point[2] for point in landmarks):
                shapes.append(shape(result.names[class_id], score, points, landmarks, pose_names(model, class_id)))
        else:
            shapes.append(shape(result.names[class_id], score, points))
    return shapes


def pull_model(client, model, total, emit):
    completed = {}
    previous_stage = None

    def report(progress):
        nonlocal previous_stage
        filename = progress['status'].removeprefix('pulling ')
        completed[filename] = progress['completed']
        percent = min(100, sum(completed.values()) * 100 // total) if total else None
        stage = (filename, percent if percent is None else percent // 5 * 5)
        if previous_stage != stage:
            previous_stage = stage
            suffix = '' if percent is None else f' · {percent}%'
            emit('state', message=translate(f'正在下载 {model} · {filename}{suffix}',
                                            f'Downloading {model} · {filename}{suffix}'))
            emit('progress', percent=percent)

    client.pull(model, progress=report)


def load_model(client, model, emit, *, prepare=False, offline=False):
    from osam.types import NotPulledError

    info = client.show(model)
    if not offline and (prepare or info.size is None):
        emit('progress', percent=None)
        if info.size is None:
            total = ''
            if info.download_size is not None:
                megabytes = round(info.download_size / (1024 * 1024))
                total = f' · {megabytes} MiB'
            emit('state', message=translate(f'正在下载自动标注模型 {model}{total}。',
                                            f'Downloading auto-labeling model {model}{total}.'))
        else:
            emit('state', message=translate(f'正在校验模型缓存 {model}…', f'Checking the cached model {model}…'))
        pull_model(client, model, info.download_size, emit)
        emit('progress', percent=None)
    emit('state', message=translate(f'正在加载自动标注模型 {model}（CPU）', f'Loading auto-labeling model {model} (CPU)'))
    try:
        client.load(model, keep_alive=-1)
    except NotPulledError as error:
        if not offline:
            raise
        raise RuntimeError(translate('划线模型文件缺失或损坏，请打开「自动标注」并重新加载模型。',
                                     'The stroke model is missing or damaged. Open Auto-label and load the model again.')) from error
    return info


def prepare_annotation(emit):
    import osam

    with osam.Client(in_process=True, device='cpu', auto_pull=False) as client:
        load_model(client, SEGMENTER, emit, prepare=True)
    emit('complete')


def model_image(image, info):
    height, width = info.input_shape(height=image.height, width=image.width)
    if image.width > width or image.height > height:
        image = image.resize((max(1, width), max(1, height)), Image.Resampling.BILINEAR)
    return np.asarray(image)


def osam_box(annotation, source_size, image_size):
    box = annotation.bounding_box
    if box is None:
        return None
    scale_x = image_size[0] / source_size[0]
    scale_y = image_size[1] / source_size[1]
    return rectangle((box.xmin * scale_x, box.ymin * scale_y, (box.xmax + 1) * scale_x, (box.ymax + 1) * scale_y), image_size)


def read_stroke(path, image_size):
    message = translate('笔迹无效。请在目标内部点击或重新涂画。',
                        'The stroke is invalid. Click or redraw inside the object.')
    try:
        with path.open('rb') as file:
            data = file.read(MAX_STROKE_BYTES + 1)
        points = json.loads(data) if len(data) <= MAX_STROKE_BYTES else None
    except (OSError, ValueError, RecursionError) as error:
        raise ValueError(message) from error
    if not isinstance(points, list) or not 1 <= len(points) <= MAX_STROKE_POINTS:
        raise ValueError(message)
    for point in points:
        if not isinstance(point, list) or len(point) != 2 or any(
            type(value) not in (int, float) or not 0 <= value <= limit
            for value, limit in zip(point, image_size)
        ):
            raise ValueError(message)
    return np.asarray(points, dtype=float)


def segment_box(client, frame, box, original_size):
    height, width = frame.shape[:2]
    scale = np.array((width / original_size[0], height / original_size[1]))
    prompt = np.clip(np.asarray(box) * scale, (0, 0), (width - 1, height - 1)).ravel()
    results = client.segment(SEGMENTER, frame, box=prompt, keep_alive=-1)
    return result_contour(results[0], scale) if results else None


def result_contour(result, scale):
    # OSAM returns a mask cropped to the predicted bounding box in frame pixels.
    if result.mask is None or result.bounding_box is None:
        return None
    contour = largest_contour(result.mask)
    if contour is None:
        return None
    offset = np.array((result.bounding_box.xmin, result.bounding_box.ymin))
    return ((contour + offset) / scale).tolist()


def segment_stroke(client, frame, stroke, original_size, task):
    height, width = frame.shape[:2]
    scale = np.array((width / original_size[0], height / original_size[1]))
    # The canvas uses image edges. OSAM locates the first pixel center at zero.
    points = np.clip(stroke * scale - 0.5, (0, 0), (width - 1, height - 1))
    results = client.segment(SEGMENTER, frame, points=points, point_labels=[1] * len(points), keep_alive=-1)
    if not results:
        return None
    result = results[0]
    if result.mask is None or result.bounding_box is None:
        return None
    offset = np.array((result.bounding_box.xmin, result.bounding_box.ymin))
    pixels = np.rint(points).astype(int) - offset
    inside = ((pixels >= 0) & (pixels < result.mask.shape[::-1])).all(axis=1)
    x, y = pixels[inside].T
    if np.count_nonzero(result.mask[y, x]) * 2 <= len(points):
        return None
    if task == 'detect':
        return osam_box(result, (width, height), original_size)
    return result_contour(result, scale)


def from_osam(args, image, emit, session=None):
    if args.task not in ('detect', 'segment'):
        raise ValueError(translate('划线和文字辅助适用于矩形框检测和实例分割。关键点和旋转框请选择本地模型。',
                                   'Stroke and text prompts support bounding box detection and instance segmentation. Use a local model for keypoints or oriented boxes.'))
    if args.box is not None and (args.task != 'segment' or not args.label or not args.label.strip()):
        raise ValueError(translate('框选辅助需要实例分割项目和类别名称。',
                                   'Box prompts require an instance segmentation project and a class name.'))
    stroke = None
    if args.stroke is not None:
        if not args.label or not args.label.strip():
            raise ValueError(translate('笔迹辅助需要类别名称。', 'Stroke prompts require a class name.'))
        stroke = read_stroke(args.stroke, image.size)
    try:
        import osam
    except ModuleNotFoundError as exc:
        raise RuntimeError(translate('自动标注依赖尚未安装。请重新准备自动标注环境。',
                                     'Auto-labeling dependencies are missing. Set up the auto-labeling environment again.')) from exc

    # In-process CPU inference keeps source images on this PC and works without CUDA.
    from contextlib import nullcontext
    with (nullcontext(session[0]) if session else osam.Client(in_process=True, device='cpu', auto_pull=False)) as client:
        if stroke is not None:
            frame = model_image(image, session[1] if session else load_model(client, SEGMENTER, emit, offline=args.offline_model))
            emit('state', message=translate('正在根据笔迹定位目标。', 'Finding the object from the stroke.'))
            points = segment_stroke(client, frame, stroke, image.size, args.task)
            return [] if points is None else [shape(args.label.strip(), 1, points)]

        if args.box is not None:
            box = rectangle(args.box, image.size)
            if box is None:
                raise ValueError(translate('框选范围太小，请重新框选目标。', 'The selected area is too small. Draw a new box around the object.'))
            frame = model_image(image, session[1] if session else load_model(client, SEGMENTER, emit, offline=args.offline_model))
            contour = segment_box(client, frame, box, image.size)
            return [] if contour is None else [shape(args.label.strip(), 1, contour)]

        classes = prompt_classes(args.prompt)
        frame = model_image(image, load_model(client, DETECTOR, emit))
        emit('state', message=translate('正在根据提示词寻找目标。', 'Finding objects that match the text prompts.'))
        predictions = client.segment(DETECTOR, frame, texts=[text for text, _ in classes.values()],
                                     include_masks=False, score_threshold=args.confidence,
                                     max_annotations=MAX_SHAPES, keep_alive=-1)
        candidates = []
        for prediction in predictions:
            label = classes.get((prediction.text or '').casefold())
            points = osam_box(prediction, frame.shape[1::-1], image.size)
            if label is not None and points is not None and prediction.score is not None:
                candidates.append((label[1], prediction.score, points))
        if args.task == 'detect' or not candidates:
            return [shape(name, score, points) for name, score, points in candidates]

        frame = model_image(image, load_model(client, SEGMENTER, emit))
        emit('state', message=translate(f'正在生成 {len(candidates)} 个目标的分割轮廓。',
                                        f'Generating segmentation outlines for {len(candidates)} objects.'))
        shapes = []
        for name, score, points in candidates:
            contour = segment_box(client, frame, points, image.size)
            if contour is not None:
                shapes.append(shape(name, score, contour))
        return shapes


def serve(parser, emit):
    import osam
    import sys
    with osam.Client(in_process=True, device='cpu', auto_pull=False) as client:
        info = load_model(client, SEGMENTER, emit)
        emit('complete')
        for line in sys.stdin:
            try:
                args = parser.parse_args(json.loads(line))
                if args.command != 'annotate' or not args.offline_model:
                    raise ValueError('Invalid gesture request')
                run(args, emit, (client, info))
            except Exception as error:
                emit('error', message=str(error))


def run(args, emit, session=None):
    if not 0 <= args.confidence <= 1:
        raise ValueError(translate('置信度必须在 0 到 1 之间。', 'Confidence must be between 0 and 1.'))
    with Image.open(args.image) as source:
        image = ImageOps.exif_transpose(source).convert('RGB')
    shapes = from_yolo(args, image) if args.model is not None else from_osam(args, image, emit, session)
    output = {'width': image.width, 'height': image.height, 'shapes': shapes}
    args.output.write_text(json.dumps(output, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    emit('complete', output=str(args.output), task=args.task, count=len(shapes))

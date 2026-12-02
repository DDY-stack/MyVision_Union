"""Export paired originals and masks that are eligible for training."""
from pathlib import Path
import shutil
from tempfile import TemporaryDirectory
from time import monotonic


TOOL_NAME = '10、导出已确认样本'
TOOL_CATEGORY = '样本管理'
TOOL_DESC = '先核对原图和 mask 的同名配对，再成对复制没有黄色感叹号的样本，保留原名、格式和子目录。'
TOOL_RUN_LABEL = '导出已确认样本'
RUNTIME = 'app'
PARAMS = [
    {'name': 'image_dir', 'label': '输入原图文件夹（image）', 'type': 'dir', 'required': True,
     'default': '', 'show_in_simple': True},
    {'name': 'mask_dir', 'label': '输入二值 mask 文件夹', 'type': 'dir', 'required': True,
     'default': '', 'show_in_simple': True},
    {'name': 'output_dir', 'label': '输出文件夹', 'type': 'dir', 'required': True,
     'default': '', 'show_in_simple': True, 'help': '在这里生成 image 和 mask 两个子目录。如果这两个子目录已存在，需要为空。'},
]


def _check_destination(folder):
    if folder.resolve() != folder or folder.is_symlink():
        raise ValueError(f'输出子目录指向其他位置，请另选输出文件夹：{folder}')
    if folder.exists() and (not folder.is_dir() or any(folder.iterdir())):
        raise ValueError(f'输出位置已被占用，请另选输出文件夹：{folder}')


def run(params, logger):
    from PyQt5.QtCore import QLockFile
    from auto_mask_state import is_pending
    from field_sample_append_tool import _append_publish
    from sam2unet_dataset import _log, _nested
    from wire_component_store import pair_files, _stamp

    paths = [str(params.get(key) or '').strip() for key in ('image_dir', 'mask_dir', 'output_dir')]
    if not all(paths):
        raise ValueError('请选择输入原图、输入 mask 和输出文件夹。')
    images, masks, output = (Path(value).expanduser().resolve() for value in paths)
    image_out, mask_out = output / 'image', output / 'mask'
    for source in (images, masks):
        if any(_nested(source, target) for target in (image_out.resolve(), mask_out.resolve())):
            raise ValueError(f'输入目录与导出目录重叠，请另选输出位置：{source}')

    _log(logger, '正在核对原图和 mask 的文件名及子目录。')
    pairs = pair_files(images, masks)
    _log(logger, f'已配对 {len(pairs)} 对，正在读取 8 号工具的待确认标记。')
    revisions = {}
    approved = []
    for pair in pairs:
        revisions[pair.mask_path] = _stamp(pair.mask_path)
        try:
            pending = is_pending(pair.mask_path)
        except (OSError, ValueError) as exc:
            raise ValueError(f'无法读取 mask 的确认状态：{pair.mask_path}（{exc}）') from exc
        if not pending:
            revisions[pair.image_path] = _stamp(pair.image_path)
            approved.append(pair)
    skipped = len(pairs) - len(approved)
    _log(logger, f'准备导出 {len(approved)} 对，跳过黄标 {skipped} 对。')

    output.mkdir(parents=True, exist_ok=True)
    lock = QLockFile(str(output / '.export-reviewed.lock'))
    lock.setStaleLockTime(0)
    if not lock.tryLock(0):
        raise RuntimeError(f'无法锁定输出目录，请检查权限或等待其他导出完成：{output}')
    try:
        for target in (image_out, mask_out):
            _check_destination(target)
        with TemporaryDirectory(prefix='.reviewed-', dir=output) as tmp:
            files = []
            last_log = monotonic()
            for i, pair in enumerate(approved, 1):
                for src, dest in ((pair.image_path, image_out / pair.relative),
                                  (pair.mask_path, mask_out / pair.mask_path.relative_to(masks))):
                    staged = Path(tmp) / str(len(files))
                    shutil.copy2(src, staged)
                    files.append((staged, dest))
                if i == len(approved) or monotonic() - last_log >= 3:
                    _log(logger, f'正在复制样本 {i}/{len(approved)}。')
                    last_log = monotonic()

            # Changes made in an open editor during a long copy must not create a mixed batch.
            if pair_files(images, masks) != pairs:
                raise ValueError('导出期间输入文件清单发生变化，请重新导出。')
            for path, stamp in revisions.items():
                if _stamp(path) != stamp:
                    raise ValueError(f'导出期间样本已被修改，请重新导出：{path}')
            for target in (image_out, mask_out):
                _check_destination(target)
                target.mkdir(exist_ok=True)
            _append_publish(files)
    finally:
        lock.unlock()

    message = f'已导出 {len(approved)} 对，跳过黄色感叹号 {skipped} 对。输出目录：{output}'
    _log(logger, message)
    return dict(success=True, message=message, output_dir=str(output),
                paired=len(pairs), exported=len(approved), skipped=skipped)

"""Append field images and optional binary masks to their respective output folders."""
from __future__ import annotations

import os
from contextlib import ExitStack, closing
from pathlib import Path
import re
import shutil
import sys
from tempfile import TemporaryDirectory
from time import monotonic

from PyQt5 import QtCore, QtGui, QtWidgets
from PyQt5.QtCore import QLockFile

# Source plugins run inside the toolbox and may also be opened directly for diagnostics.
if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "_app"))


TOOL_NAME = '9、样本追加'
TOOL_CATEGORY = '样本管理'
TOOL_PARAM_WIDGET = 'SampleRecipeWidget'
TOOL_RUN_LABEL = '开始追加'
TOOL_DESC = '将原图和可选的二值 mask 分别追加到指定的原图目录和 mask 目录。重名时一对文件使用相同编号。'
RUNTIME = 'app'
PARAMS = []


def _append_directory(value, label, *, must_exist):
    if value is None or not str(value).strip():
        raise ValueError(f'请选择{label}。')
    path = Path(value).expanduser().resolve()
    if not path.is_dir() and (must_exist or path.exists()):
        raise ValueError(f'{label}不是可用的文件夹：{path}')
    return path


def _append_images(directory):
    from sam2unet_dataset import IMAGE_SUFFIXES

    if not directory.exists():
        return []
    if not directory.is_dir():
        raise ValueError(f'图片目录被文件占用：{directory}')
    return sorted((f.relative_to(directory) for f in directory.rglob('*')
                   if f.suffix.lower() in IMAGE_SUFFIXES and f.is_file()),
                  key=lambda rel: (str(rel).casefold(), str(rel)))


def _append_key(relative):
    return relative.with_suffix('').as_posix().casefold()


def _append_pairs(images, masks):
    originals = _append_images(images)
    if not originals:
        raise ValueError(f'原图目录没有找到支持的图片：{images}')
    mask_index = {}
    if masks is not None:
        for rel in _append_images(masks):
            key = _append_key(rel)
            if key in mask_index:
                raise ValueError(f'同一来源有两个同名 mask，无法唯一配对：{mask_index[key]}、{rel}')
            mask_index[key] = rel
    paired_keys = set()
    pairs = []
    for rel in originals:
        key = _append_key(rel)
        mask_rel = mask_index.get(key)
        if mask_rel is not None:
            if key in paired_keys:
                raise ValueError(f'一个 mask 对应多张同名原图：{mask_rel}。请将这些样本分到不同子目录。')
            paired_keys.add(key)
        pairs.append((rel, mask_rel))
    unmatched = [str(rel) for key, rel in mask_index.items() if key not in paired_keys]
    if unmatched:
        raise ValueError('以下 mask 没有配对原图：\n' + '\n'.join(unmatched[:20]))
    return pairs


def _append_names(pairs, image_out, mask_out):
    occupied = {_append_key(rel) for folder in (image_out, mask_out)
                if folder is not None for rel in _append_images(folder)}
    preferred = {_append_key(rel) for rel, _ in pairs}
    for original, mask in pairs:
        base = original.stem
        dest = original
        if _append_key(dest) in occupied:
            numbered = re.fullmatch(r'(.+) \(([2-9]|[1-9]\d+)\)', base)
            number = int(numbered[2]) + 1 if numbered else 2
            prefix = numbered[1] if numbered else base
            while True:
                base = f'{prefix} ({number})'
                dest = original.with_name(base + original.suffix)
                if _append_key(dest) not in occupied and _append_key(dest) not in preferred:
                    break
                number += 1
        occupied.add(_append_key(dest))
        mask_dest = dest.with_name(base + mask.suffix) if mask is not None else None
        yield original, mask, dest, mask_dest


def _append_log(logger, message):
    write = getattr(logger, 'info', None) or logger
    if callable(write):
        write(message)


def _append_stamp(path):
    st = path.stat()
    return st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns


def _append_stage(sources, staging, image_out, mask_out, plan, logger):
    from PIL import Image
    from mask_io import validate_binary_mask

    files = []
    last = monotonic()
    for i, (image, mask, image_dest, mask_dest) in enumerate(plan, 1):
        entries = [(sources[0] / image, image_out / image_dest, image_out)]
        if mask is not None:
            entries.append((sources[1] / mask, mask_out / mask_dest, mask_out))
        stamps = [_append_stamp(source) for source, _, _ in entries]
        staged = []
        for source, dest, base in entries:
            if dest.resolve() != dest or not dest.is_relative_to(base):
                raise ValueError(f'目标路径经过链接，请核对：{dest}')
            if dest.exists() or dest.is_symlink():
                raise FileExistsError(f'目标已被占用：{dest}')
            temp = staging[base] / f'{len(files)}.part'
            shutil.copyfile(source, temp)
            staged.append(temp)
            files.append((temp, dest))
        if stamps != [_append_stamp(source) for source, _, _ in entries]:
            raise ValueError(f'追加期间原图或 mask 已被修改，请重新追加：{image}')
        try:
            # Image.close() also releases a BMP/TIFF mmap when validation raises.
            with closing(Image.open(staged[0])) as rgb:
                size = rgb.size
                rgb.load()
            if mask is not None:
                with closing(Image.open(staged[1])) as lab:
                    if lab.size != size:
                        raise ValueError(f'尺寸不一致，原图 {size}，mask {lab.size}')
                    validate_binary_mask(lab)
        except (OSError, ValueError) as exc:
            raise ValueError(f'样本 {image} 校验失败：{exc}') from exc
        if i == len(plan) or monotonic() - last > 2:
            _append_log(logger, f'已校验并暂存 {i}/{len(plan)} 张原图。')
            last = monotonic()
    return files


def _append_publish(files):
    published = []
    try:
        for temp, dest in files:
            dest.parent.mkdir(parents=True, exist_ok=True)
            if os.name == 'nt':
                # Windows rename is same-volume and fails if the target already exists.
                temp.rename(dest)
            else:
                os.link(temp, dest)
            published.append(dest)
    except BaseException:
        for dest in reversed(published):
            dest.unlink(missing_ok=True)
        raise


def append_samples_to_dirs(image_dir, mask_dir, target_image_dir, target_mask_dir=None, logger=None):
    images = _append_directory(image_dir, '来源 image 目录', must_exist=True)
    masks = (_append_directory(mask_dir, '来源 mask 目录', must_exist=True)
             if mask_dir is not None and str(mask_dir).strip() else None)
    image_out = _append_directory(target_image_dir, '目标 image 目录', must_exist=False)
    mask_out = None
    if masks is not None or (target_mask_dir is not None and str(target_mask_dir).strip()):
        mask_out = _append_directory(target_mask_dir, '目标 mask 目录', must_exist=False)

    folders = [p for p in (images, masks, image_out, mask_out) if p is not None]
    for i, folder in enumerate(folders):
        for other in folders[:i]:
            if folder.is_relative_to(other) or other.is_relative_to(folder):
                raise ValueError(f'image 和 mask 的来源、目标文件夹须彼此独立：{folder}、{other}')

    pairs = _append_pairs(images, masks)
    mask_count = sum(mask is not None for _, mask in pairs)
    write_dirs = [image_out]
    if mask_count:
        write_dirs.append(mask_out)
    for folder in write_dirs:
        folder.mkdir(parents=True, exist_ok=True)

    # Lock individual destinations because two jobs can share only one of them.
    lock_dirs = [image_out]
    if mask_out is not None and mask_out.is_dir():
        lock_dirs.append(mask_out)
    with ExitStack() as stack:
        for folder in sorted(lock_dirs):
            lock = QLockFile(str(folder / '.field-sample-append.lock'))
            lock.setStaleLockTime(0)
            if not lock.tryLock(0):
                raise RuntimeError(f'无法锁定目标目录 {folder}。请检查写入权限，或等其他追加任务完成后重试。')
            stack.callback(lock.unlock)

        plan = list(_append_names(pairs, image_out, mask_out))
        renamed = sum(image != dest for image, _, dest, _ in plan)
        _append_log(logger, f'准备追加 {len(plan)} 张原图，匹配 {mask_count} 张 mask。')
        # Each output may be on a different drive. Stage beside its own final files
        # so publishing stays an exclusive same-volume rename on Windows.
        staging = {
            folder: Path(stack.enter_context(TemporaryDirectory(prefix='.sample-append-', dir=folder)))
            for folder in write_dirs
        }
        files = _append_stage((images, masks), staging, image_out, mask_out, plan, logger)
        _append_publish(files)

    missing = len(plan) - mask_count
    message = (f'已追加原图 {len(plan)} 张、mask {mask_count} 张；'
               f'仅原图 {missing} 张，重名加后缀 {renamed} 张。')
    _append_log(logger, message)
    return dict(success=True, message=message, image_count=len(plan), mask_count=mask_count,
                renamed_count=renamed, missing_mask_count=missing, target_image_dir=str(image_out),
                target_mask_dir=str(mask_out) if mask_out is not None else '')


def append_samples(image_dir, mask_dir, target_dir, logger=None):
    """Accept saved jobs from the original single-root workflow."""
    target = _append_directory(target_dir, '目标集合目录', must_exist=False)
    result = append_samples_to_dirs(image_dir, mask_dir, target / 'image', target / 'mask', logger)
    result['output_dir'] = str(target)
    return result


class DirectoryEdit(QtWidgets.QLineEdit):
    def __init__(self, name, placeholder, parent=None):
        super().__init__(parent)
        self.setObjectName(name)
        self.setPlaceholderText(placeholder)
        self.setClearButtonEnabled(True)
        self.setAcceptDrops(True)

    @staticmethod
    def dropped_directory(event):
        urls = event.mimeData().urls()
        if len(urls) == 1 and urls[0].isLocalFile():
            folder = Path(urls[0].toLocalFile())
            if folder.is_dir():
                return str(folder)
        return None

    def dragEnterEvent(self, event):
        if self.dropped_directory(event):
            event.acceptProposedAction()
        else:
            event.ignore()

    def dragMoveEvent(self, event):
        self.dragEnterEvent(event)

    def dropEvent(self, event):
        folder = self.dropped_directory(event)
        if folder:
            self.setText(folder)
            event.acceptProposedAction()
        else:
            event.ignore()

    def path(self):
        return self.text().strip().strip('"')


# Pixel glyphs are drawn on the logical grid so their edges stay crisp at any display scale.
def _slot_icon(kind, scale=3):
    tiles = {
        'image_dir': (
            '................', '.dddddddddddddd.', '.dwwwwwwwwwwwwd.', '.dwbbbbbbbbybwd.',
            '.dwbbbbbbbyyywd.', '.dwbbbgbbbbybwd.', '.dwbbgggbbbbbwd.', '.dwbgggggbgbbwd.',
            '.dwggghhggggbwd.', '.dwgghhhhggggwd.', '.dwhhhhhhggggwd.', '.dwwwwwwwwwwwwd.',
            '.dwwwwwwwwwwwwd.', '.dddddddddddddd.', '................', '................'),
        'mask_dir': (
            '................', '.dddddddddddddd.', '.dkkkkkkkkkkkkd.', '.dkwwkkkkkkkkkd.',
            '.dkwwwkkkkkkkkd.', '.dkkwwkkkkkkkkd.', '.dkkkwwkkkkkkkd.', '.dkkkkwwkkkkkkd.',
            '.dkkkkkwwwkkkkd.', '.dkkkkkkkwwkkkd.', '.dkkkkkkkkwwwkd.', '.dkkkkkkkkwwwkd.',
            '.dkkkkkkkkkkkkd.', '.dddddddddddddd.', '................', '................'),
    }
    colours = {'d': '#293e34', 'w': '#f3f6e9', 'b': '#8cbfcb', 'y': '#e8c76b',
               'g': '#77a470', 'h': '#426854', 'k': '#43544a', 'o': '#ca9a60'}
    art = QtGui.QImage(16, 16, QtGui.QImage.Format_ARGB32)
    art.fill(QtCore.Qt.transparent)
    for y, row in enumerate(tiles[kind]):
        for x, shade in enumerate(row):
            if shade in colours:
                art.setPixelColor(x, y, QtGui.QColor(colours[shade]))
    return QtGui.QPixmap.fromImage(art).scaled(16 * scale, 16 * scale, QtCore.Qt.KeepAspectRatio,
                                              QtCore.Qt.FastTransformation)


class FolderSlot(QtWidgets.QFrame):
    def __init__(self, key, title, optional=False, parent=None):
        super().__init__(parent)
        self.setObjectName('folderSlot')
        self.setAcceptDrops(True)
        destination = key.startswith('target_')
        self.setProperty('destination', destination)
        self.setSizePolicy(QtWidgets.QSizePolicy.Expanding, QtWidgets.QSizePolicy.Preferred)
        layout = QtWidgets.QGridLayout(self)
        layout.setContentsMargins(9, 7, 9, 7)
        layout.setSpacing(4)
        self.icon = QtWidgets.QToolButton()
        self.icon.setObjectName('slotIcon')
        self.icon.setFixedSize(48, 48)
        self.icon.setIcon(QtGui.QIcon(_slot_icon(key.removeprefix('target_'))))
        self.icon.setIconSize(QtCore.QSize(41, 41))
        self.title = ('目标' if destination else '来源') + title
        self.icon.setToolTip('选择' + self.title + '文件夹')
        self.icon.setAccessibleName(self.icon.toolTip())
        self.icon.setCursor(QtCore.Qt.PointingHandCursor)
        self.icon.clicked.connect(self.browse)
        layout.addWidget(self.icon, 0, 0, 2, 1, QtCore.Qt.AlignVCenter)
        layout.setColumnMinimumWidth(1, 2)
        header = QtWidgets.QHBoxLayout()
        header.setSpacing(4)
        text = QtWidgets.QLabel(title)
        text.setObjectName('slotTitle')
        header.addWidget(text)
        if optional:
            self.requirement = QtWidgets.QLabel('选填')
            self.requirement.setObjectName('optional')
            header.addWidget(self.requirement)
        header.addStretch(1)
        pick = QtWidgets.QToolButton()
        pick.setObjectName('browseSlot')
        pick.setText('选择')
        pick.setFixedWidth(34)
        pick.setAccessibleName(self.icon.toolTip())
        pick.setCursor(QtCore.Qt.PointingHandCursor)
        pick.clicked.connect(self.browse)
        header.addWidget(pick)
        layout.addLayout(header, 0, 2)
        self.path_edit = DirectoryEdit(key, '输入或拖入文件夹')
        self.path_edit.setAccessibleName(self.title + '文件夹')
        self.path_edit.setMinimumWidth(30)
        self.path_edit.setSizePolicy(QtWidgets.QSizePolicy.Ignored, QtWidgets.QSizePolicy.Fixed)
        self.path_edit.textChanged.connect(self.refresh_style)
        layout.addWidget(self.path_edit, 1, 2)
        layout.setColumnStretch(2, 1)
        self.refresh_style()

    def refresh_style(self):
        self.path_edit.setToolTip(self.path_edit.path() or self.path_edit.placeholderText())
        selected = bool(self.path_edit.path())
        if self.property('selected') != selected:
            self.setProperty('selected', selected)
            self.style().unpolish(self)
            self.style().polish(self)

    def browse(self):
        folder = QtWidgets.QFileDialog.getExistingDirectory(self, '选择' + self.title + '文件夹',
                                                           self.path_edit.path())
        if folder:
            self.path_edit.setText(folder)

    def dragEnterEvent(self, event):
        if DirectoryEdit.dropped_directory(event):
            event.acceptProposedAction()
        else:
            event.ignore()

    def dragMoveEvent(self, event):
        self.dragEnterEvent(event)

    def dropEvent(self, event):
        folder = DirectoryEdit.dropped_directory(event)
        if folder:
            self.path_edit.setText(folder)
            event.acceptProposedAction()
        else:
            event.ignore()


_RECIPE_STYLE = '''
    QFrame#recipeBoard {background: #f1f4ed; border: 1px solid #c9d1c1; border-top: 3px solid #65875d;
                       border-radius: 5px;}
    QLabel#recipeName {color: #283f33; font-size: 19px; font-weight: 700; background: transparent;}
    QFrame#folderSlot {background: #fafbf7; border: 1px solid #c8d0c2;
                       border-bottom: 2px solid #b7c2b0; border-radius: 4px;}
    QFrame#folderSlot[destination="true"] {background: #f9fcf2; border-color: #a3b797;}
    QFrame#folderSlot[selected="true"] {border-color: #779d74;}
    QToolButton#slotIcon {background: #e0e6d8; border: 2px solid #f5f7f1;
                          border-top-color: #bac3b0; border-left-color: #bac3b0; border-radius: 1px;}
    QToolButton#slotIcon:hover {background: #d4e2cb;}
    QLabel#slotTitle {font-size: 14px; font-weight: 700; color: #293d32; background: transparent;}
    QLabel#optional {font-size: 11px; color: #617160; background: transparent;}
    QToolButton#browseSlot {background: transparent; border: none; color: #345f43;
                            font-size: 12px; padding: 0px 1px;}
    QToolButton#browseSlot:hover {color: #184923; text-decoration: underline;}
    QLineEdit {border: 1px solid #d4dccf; border-radius: 3px; padding: 2px 4px; background: white;
               color: #35483b; font-size: 12px; min-height: 18px;}
    QLineEdit:focus {border-color: #55855b;}
    QLabel#arrow {color: #76896f; background: transparent; font-size: 28px; font-weight: 700;}
    QLabel#columnTitle {color: #486346; font-size: 13px; font-weight: 600; background: transparent;}
    QLabel#naming {color: #526452; font-size: 12px; background: transparent;}
'''


class SampleRecipeWidget(QtWidgets.QWidget):
    valuesChanged = QtCore.pyqtSignal()

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setStyleSheet(_RECIPE_STYLE)
        outer = QtWidgets.QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        board = QtWidgets.QFrame()
        board.setObjectName('recipeBoard')
        outer.addWidget(board)
        rows = QtWidgets.QVBoxLayout(board)
        rows.setContentsMargins(14, 10, 14, 10)
        rows.setSpacing(7)
        name = QtWidgets.QLabel('样本合成台')
        name.setObjectName('recipeName')
        rows.addWidget(name)
        grid = QtWidgets.QGridLayout()
        grid.setHorizontalSpacing(7)
        grid.setVerticalSpacing(6)
        grid.setColumnStretch(0, 1)
        grid.setColumnStretch(2, 1)
        for column, text in ((0, '来源文件夹'), (2, '目标文件夹')):
            heading = QtWidgets.QLabel(text)
            heading.setObjectName('columnTitle')
            grid.addWidget(heading, 0, column)

        self.edits = {}
        for row, (kind, title) in enumerate((('image', 'image 原图'), ('mask', 'mask')), start=1):
            source_key = kind + '_dir'
            destination_key = 'target_' + source_key
            source = FolderSlot(source_key, title, optional=kind == 'mask')
            destination = FolderSlot(destination_key, title, optional=kind == 'mask')
            arrow = QtWidgets.QLabel('➜')
            arrow.setObjectName('arrow')
            arrow.setAlignment(QtCore.Qt.AlignCenter)
            grid.addWidget(source, row, 0)
            grid.addWidget(arrow, row, 1)
            grid.addWidget(destination, row, 2)
            self.edits[source_key] = source.path_edit
            self.edits[destination_key] = destination.path_edit
            if kind == 'mask':
                self.mask_requirement = destination.requirement
        rows.addLayout(grid)
        naming = QtWidgets.QLabel('文件直接写入右侧所选目录。重名时，原图和 mask 共用 (2)、(3) 等后缀。')
        naming.setObjectName('naming')
        naming.setWordWrap(True)
        rows.addWidget(naming)
        for edit in self.edits.values():
            edit.textChanged.connect(self.selection_changed)
        self.selection_changed()

    def selection_changed(self):
        self.mask_requirement.setText('必填' if self.edits['mask_dir'].path() else '选填')
        self.valuesChanged.emit()

    def is_ready(self):
        return bool(self.edits['image_dir'].path() and self.edits['target_image_dir'].path()
                    and (not self.edits['mask_dir'].path() or self.edits['target_mask_dir'].path()))

    def values(self):
        return {name: edit.path() for name, edit in self.edits.items()}

    def set_values(self, values):
        restored = dict(values)
        old_root = restored.get('target_dir')
        if old_root:
            restored.setdefault('target_image_dir', str(Path(old_root) / 'image'))
            restored.setdefault('target_mask_dir', str(Path(old_root) / 'mask'))
        for name, edit in self.edits.items():
            edit.setText(str(restored.get(name) or ''))

    def validate(self):
        if not self.edits['image_dir'].path():
            raise ValueError('请选择原图文件夹。')
        if not self.edits['target_image_dir'].path():
            raise ValueError('请选择原图的目标文件夹。')
        if self.edits['mask_dir'].path() and not self.edits['target_mask_dir'].path():
            raise ValueError('已选择来源 mask，请选择对应的目标 mask 文件夹。')


class AppendWorker(QtCore.QThread):
    progress = QtCore.pyqtSignal(str)

    def __init__(self, paths, parent):
        super().__init__(parent)
        self.paths = paths
        self.result = None
        self.error = None

    def run(self):
        try:
            self.result = append_samples_to_dirs(**self.paths, logger=self.progress.emit)
        except Exception as exc:
            self.error = str(exc) or type(exc).__name__


class AppendWindow(QtWidgets.QDialog):
    def __init__(self, logger=None, parent=None):
        super().__init__(parent)
        self.logger = logger
        self.worker = None
        self.setWindowTitle('9、样本追加')
        self.setWindowFlag(QtCore.Qt.WindowContextHelpButtonHint, False)
        self.resize(790, 370)
        layout = QtWidgets.QVBoxLayout(self)
        self.recipe = SampleRecipeWidget(self)
        layout.addWidget(self.recipe)

        self.status = QtWidgets.QLabel('请选择来源原图和对应的目标文件夹。')
        self.status.setObjectName('status')
        self.status.setWordWrap(True)
        self.status.setTextFormat(QtCore.Qt.PlainText)
        self.status.setTextInteractionFlags(QtCore.Qt.TextSelectableByMouse)
        layout.addWidget(self.status)
        layout.addStretch()
        footer = QtWidgets.QHBoxLayout()
        self.activity = QtWidgets.QProgressBar()
        self.activity.setRange(0, 0)
        self.activity.setMaximumWidth(150)
        self.activity.setTextVisible(False)
        self.activity.hide()
        footer.addWidget(self.activity)
        footer.addStretch()
        self.append_button = QtWidgets.QPushButton('开始追加')
        self.append_button.setObjectName('append_button')
        self.append_button.setDefault(True)
        self.append_button.setMinimumWidth(110)
        self.append_button.clicked.connect(self.start_append)
        footer.addWidget(self.append_button)
        layout.addLayout(footer)
        self.recipe.valuesChanged.connect(self.update_action)
        self.update_action()

    def update_action(self):
        self.append_button.setEnabled(self.recipe.is_ready() and self.worker is None)

    def start_append(self):
        if self.worker is not None or not self.recipe.is_ready():
            return
        self.worker = AppendWorker(self.recipe.values(), self)
        self.recipe.setEnabled(False)
        self.update_action()
        self.activity.show()
        self.status.setText('正在检查本次追加的图片…')
        self.worker.progress.connect(self.show_progress)
        self.worker.finished.connect(self.append_finished)
        self.worker.start()

    def show_progress(self, message):
        self.status.setText(message)
        if self.logger:
            self.logger.info(message)

    def append_finished(self):
        worker = self.worker
        self.worker = None
        self.activity.hide()
        self.recipe.setEnabled(True)
        if worker.error is not None:
            self.status.setText('追加失败：' + worker.error)
            if self.logger:
                self.logger.error(self.status.text())
        else:
            self.status.setText(worker.result['message'])
        self.update_action()
        worker.deleteLater()

    def reject(self):
        if self.worker is None:
            super().reject()
        else:
            self.status.setText('追加正在进行，请等本次操作完成后再关闭。')

    def closeEvent(self, event):
        if self.worker is None:
            super().closeEvent(event)
        else:
            self.reject()
            event.ignore()


def main(logger=None, argv=None):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication(sys.argv[:1] if argv is None else argv)
    window = AppendWindow(logger)
    window.exec_()
    return 0


def run(params, logger):
    if 'target_image_dir' in params or 'target_mask_dir' in params:
        return append_samples_to_dirs(params.get('image_dir'), params.get('mask_dir'),
                                      params.get('target_image_dir'), params.get('target_mask_dir'), logger=logger)
    if any(key in params for key in ('image_dir', 'mask_dir', 'target_dir')):
        return append_samples(params.get('image_dir'), params.get('mask_dir'), params.get('target_dir'), logger=logger)
    logger.info('打开样本追加窗口')
    code = main(logger=logger)
    return {'success': code == 0, 'message': '样本追加窗口已关闭'}


if __name__ == '__main__':
    raise SystemExit(main())

"""
PyInstaller Runtime Hook：修复 stdout/stderr 为 None 的问题
=============================================================
windowed 模式（无控制台）下 sys.stdout / sys.stderr 是 None，
numpy.f2py / scipy 等库 import 时调用 print 会崩溃。
本 hook 在 app.py 之前执行，先修好 stdout/stderr。
"""

import sys


class _NullWriter:
    def write(self, text):
        pass

    def flush(self):
        pass

    def isatty(self):
        return False

    def fileno(self):
        raise OSError("No underlying fileno")


try:
    if sys.stdout is None:
        sys.stdout = _NullWriter()
    if sys.stderr is None:
        sys.stderr = _NullWriter()
except Exception:
    sys.stdout = _NullWriter()
    sys.stderr = _NullWriter()

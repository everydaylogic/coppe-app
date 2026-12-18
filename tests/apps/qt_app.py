import time
from PySide6.QtCore import QEvent
from PySide6.QtWidgets import QApplication, QPlainTextEdit


class Box(QPlainTextEdit):
    def log(self, *what):
        print("      Qt", time.strftime("%H:%M:%S") + ".%03d" % (time.time() % 1 * 1000), *what, flush=True)

    def event(self, e):
        if e.type() == QEvent.KeyPress:
            self.log("key", e.key(), e.modifiers().value)
        return super().event(e)

    def insertFromMimeData(self, data):
        self.log("paste", data.hasText(), len(data.text()))
        super().insertFromMimeData(data)


a = QApplication([])
t = Box()
t.setWindowTitle("coppe-qt")
t.setGeometry(80, 80, 600, 300)
a.clipboard().dataChanged.connect(lambda: t.log("changed"))
t.show()
t.raise_()
t.activateWindow()
a.exec()

from PySide6.QtWidgets import QApplication, QPlainTextEdit
a = QApplication([]); t = QPlainTextEdit(); t.setWindowTitle("koppe-qt"); t.setGeometry(80, 80, 600, 300)
t.show(); t.raise_(); t.activateWindow()
a.exec()

const { app, BrowserWindow } = require('electron');
app.whenReady().then(() => {
  const w = new BrowserWindow({ x: 80, y: 60, width: 700, height: 400, title: 'coppe-electron' });
  w.loadURL('data:text/html;charset=utf-8,' + encodeURIComponent(
    '<title>coppe-electron</title><body style="margin:60px 100px;font:16px sans-serif"><div contenteditable autofocus style="border:1px solid #999;min-height:120px;padding:8px"></div><script>document.querySelector("div").focus()</script>'));
  w.focus();
});

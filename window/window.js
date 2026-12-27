const { app, BrowserWindow, Menu } = require('electron')

const icon = require('node:path').join(__dirname, 'icon.png')
const argument = process.argv.find(value => value.startsWith('--fuzzy-url='))
const url = argument && argument.slice('--fuzzy-url='.length)
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d{1,5}\/(mini\.html|\?nav=top)?$/.test(url)) {
  app.exit(1)
} else {
  app.setName('Fuzzy Macro')
  // Shares the launcher's taskbar button. Program.cs sets the same ID.
  if (process.platform === 'win32') app.setAppUserModelId('FuzzyTeam.FuzzyMacroLauncher')
  app.on('window-all-closed', () => app.quit())
  app.whenReady().then(async () => {
    const mini = url.endsWith('/mini.html')
    if (process.platform !== 'darwin') Menu.setApplicationMenu(null)
    const win = new BrowserWindow({
      title: 'Fuzzy Macro',
      icon,
      width: mini ? 340 : 1200,
      height: mini ? 232 : 820,
      useContentSize: mini,
      show: false,
      webPreferences: {
        partition: 'fuzzy',
        sandbox: true,
        contextIsolation: true,
        nodeIntegration: false
      }
    })
    win.on('page-title-updated', event => event.preventDefault())
    const contents = win.webContents
    contents.session.setPermissionRequestHandler((_, __, respond) => respond(false))
    contents.setWindowOpenHandler(() => ({ action: 'deny' }))
    for (const event of ['will-navigate', 'will-redirect']) {
      contents.on(event, (e, destination) => {
        if (new URL(destination).origin !== new URL(url).origin) e.preventDefault()
      })
    }
    // Eel can start the window just before its HTTP listener is ready.
    for (let attempt = 0; !win.isDestroyed(); attempt++) {
      try {
        await win.loadURL(url)
        win.show()
        return
      } catch (error) {
        if (win.isDestroyed()) return
        if (attempt >= 40 || error.code !== 'ERR_CONNECTION_REFUSED') {
          console.error(error)
          app.exit(1)
          return
        }
        await new Promise(resolve => setTimeout(resolve, 250))
      }
    }
  })
}

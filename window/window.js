const { app, BrowserWindow, Menu } = require('electron')

const icon = require('node:path').join(__dirname, 'icon.png')
// Fuzzy Macro finds its windows by these titles.
const views = [
  { path: /^\/(\?nav=top)?$/, title: 'Fuzzy Macro', partition: 'fuzzy', options: { width: 1200, height: 820 } },
  { path: /^\/mini\.html$/, title: 'Fuzzy Macro Mini', partition: 'fuzzy', options: { width: 340, height: 232, useContentSize: true } },
  // The report remembers its hidden graphs in a cookie, so its session is saved.
  { path: /^\/report(\?k=[\w-]+)?(#\w+)?$/, title: 'Fuzzy Macro Report', partition: 'persist:report', options: { width: 1100, height: 760 } }
]
const windows = new Map()
const argument = process.argv.find(value => value.startsWith('--fuzzy-url='))
const url = argument && argument.slice('--fuzzy-url='.length)

function viewFor(address) {
  const match = /^http:\/\/(?:localhost|127\.0\.0\.1):\d{1,5}(\/.*)$/.exec(address)
  return match && views.find(view => view.path.test(match[1]))
}

async function open(address) {
  const view = viewFor(address)
  if (!view) return
  let win = windows.get(view)
  if (win) {
    if (win.isMinimized()) win.restore()
    win.show()
  } else {
    win = new BrowserWindow({
      ...view.options,
      title: view.title,
      icon,
      show: false,
      webPreferences: {
        partition: view.partition,
        sandbox: true,
        contextIsolation: true,
        nodeIntegration: false
      }
    })
    windows.set(view, win)
    win.on('closed', () => windows.delete(view))
    win.on('page-title-updated', event => event.preventDefault())
    const contents = win.webContents
    contents.session.setPermissionRequestHandler((_, permission, respond) => respond(permission === 'clipboard-sanitized-write'))
    contents.setWindowOpenHandler(() => ({ action: 'deny' }))
    for (const event of ['will-navigate', 'will-redirect']) {
      contents.on(event, (e, destination) => {
        if (new URL(destination).origin !== new URL(view.address).origin) e.preventDefault()
      })
    }
  }
  view.address = address
  const request = view.request = Symbol()
  // Eel can start the window just before its HTTP listener is ready.
  for (let attempt = 0; !win.isDestroyed() && view.request === request; attempt++) {
    try {
      await win.loadURL(address)
      win.loaded = true
      win.show()
      return
    } catch (error) {
      if (win.isDestroyed() || view.request !== request) return
      // Replacing a load that's still going can cancel the new one too (-3).
      if (attempt >= 40 || (error.code !== 'ERR_CONNECTION_REFUSED' && error.errno !== -3)) {
        console.error(error)
        // A window that already showed its page stays open.
        if (!win.loaded) win.destroy()
        return
      }
      await new Promise(resolve => setTimeout(resolve, 250))
    }
  }
}

// A second launch hands its address to the first, so all the windows share one app.
if (!viewFor(url) || !app.requestSingleInstanceLock({ url })) {
  app.exit(viewFor(url) ? 0 : 1)
} else {
  app.setName('Fuzzy Macro')
  // Shares the launcher's taskbar button. Program.cs sets the same ID.
  if (process.platform === 'win32') app.setAppUserModelId('FuzzyTeam.FuzzyMacroLauncher')
  app.on('window-all-closed', () => app.quit())
  app.on('second-instance', (_, __, ___, { url }) => open(url))
  app.whenReady().then(() => {
    if (process.platform !== 'darwin') Menu.setApplicationMenu(null)
    return open(url)
  })
}

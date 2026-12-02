import { DEFAULTS, settings } from './common.js'

const $ = (id) => document.getElementById(id)
settings().then((s) => { $('api').value = s.api; $('web').value = s.web })

$('save').onclick = async () => {
  const api = $('api').value.trim().replace(/\/+$/, '') || DEFAULTS.api
  const web = $('web').value.trim().replace(/\/+$/, '') || DEFAULTS.web
  try {
    // Another server needs the browser's permission to be called from here.
    const granted = await chrome.permissions.request({ origins: [new URL(api).origin + '/*'] })
    if (!granted) { $('status').style.color = '#B91C1C'; $('status').textContent = 'Permission not granted'; return }
  } catch { $('status').style.color = '#B91C1C'; $('status').textContent = 'Enter a full address, e.g. https://prs.example.com'; return }
  await chrome.storage.sync.set({ api, web })
  chrome.runtime.sendMessage('refresh')
  $('status').style.color = '#059669'; $('status').textContent = 'Saved'
}

import { call, clock, secondsNow, settings } from './common.js'

const $ = (id) => document.getElementById(id)
let data = null

function show(which) { $('main').hidden = which !== 'main'; $('message').hidden = which !== 'message' }

function paint() {
  if (!data) return
  const s = secondsNow(data)
  $('time').textContent = clock(s)
  $('fill').style.width = `${Math.min(100, (s / data.targetSeconds) * 100)}%`
  $('pct').textContent = `${(Math.min(999, (s / data.targetSeconds) * 100)).toFixed(1)}% of the 8h day`
  document.body.className = data.onBreak ? 'break' : data.running ? 'running' : ''
  $('stateText').textContent = data.onBreak ? 'On break' : data.running ? 'Running' : 'Not running'
  const t = $('toggle')
  t.textContent = data.onBreak ? 'Resume' : 'Pause'
  t.className = 'btn ' + (data.onBreak ? 'resume' : 'pause')
}

async function load() {
  const { status, data: d } = await call('GET', '/api/today/me')
  const { web } = await settings()
  $('signin').href = web
  $('signin').onclick = (e) => { e.preventDefault(); chrome.tabs.create({ url: web }) }
  if (status === 401 || status === 403) { $('messageText').textContent = 'Sign in on the website first, then open this again.'; return show('message') }
  if (status === 0) { $('messageText').textContent = 'Cannot reach the PRS server.'; return show('message') }
  data = d; show('main'); paint()
  const me = await call('GET', '/api/auth/me')
  $('records').onclick = (e) => {
    e.preventDefault()
    const day = new Date().toLocaleDateString('en-CA')
    chrome.tabs.create({ url: `${web}/productivity/activity/${me.data?.id ?? ''}/${day}` })
  }
}

$('toggle').onclick = async () => {
  const b = $('toggle'); b.disabled = true
  await call('POST', data.onBreak ? '/api/breaks/resume' : '/api/breaks/pause')
  await load(); b.disabled = false
  chrome.runtime.sendMessage('refresh')
}
$('settings').onclick = (e) => { e.preventDefault(); chrome.runtime.openOptionsPage() }

setInterval(paint, 250)
load()
setInterval(load, 15000)

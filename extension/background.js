import { call, secondsNow } from './common.js'

// The toolbar badge: hours:minutes while running, "II" on a break, "!" when signed out. Refreshed every 30 seconds.
async function refresh() {
  const { status, data } = await call('GET', '/api/today/me')
  let text = '', color = '#64748B', title = 'DDD Time Tracker'
  if (status === 401 || status === 403) { text = '!'; color = '#B91C1C'; title = 'Sign in to the website to see your time' }
  else if (status === 0) { text = '?'; color = '#B45309'; title = 'Cannot reach the PRS server' }
  else if (data) {
    const s = secondsNow(data)
    const hm = `${Math.floor(s / 3600)}:${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}`
    if (data.onBreak) { text = 'II'; color = '#F59E0B'; title = `On break · ${hm} worked today` }
    else if (data.running) { text = hm; color = '#10B981'; title = `Running · ${hm} today` }
    else { text = hm; color = '#64748B'; title = `Not running · ${hm} today` }
  }
  await chrome.action.setBadgeText({ text })
  await chrome.action.setBadgeBackgroundColor({ color })
  await chrome.action.setTitle({ title })
}

// Clicking the icon opens the side panel: it stays open while you switch tabs, so the clock is always in view.
chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true })

chrome.runtime.onInstalled.addListener(() => { chrome.alarms.create('tick', { periodInMinutes: 0.5 }); refresh() })
chrome.runtime.onStartup.addListener(() => { chrome.alarms.create('tick', { periodInMinutes: 0.5 }); refresh() })
chrome.alarms.onAlarm.addListener((a) => { if (a.name === 'tick') refresh() })
chrome.runtime.onMessage.addListener((m) => { if (m === 'refresh') refresh() })

/**
 * WinGovernor telemetry receiver. Deploy as a web app: Execute as "Me", access "Anyone".
 * The URL is public, so every field is treated as hostile and nothing stored is ever returned.
 * Setup: telemetry/SETUP.md
 */
var MAX_BODY = 100000;          // characters per request
var MAX_EVENTS = 100;           // per request
var DAILY_ROW_CAP = 5000;       // rows per day across all testers
var RETENTION_DAYS = 90;
var EVENT_TYPES = ['device', 'usage', 'tweak', 'boost', 'crash', 'hang', 'hang_end', 'throttled'];

function doPost(e) {
  var lock = LockService.getScriptLock();
  try {
    lock.waitLock(20000);
    return ContentService.createTextOutput(handle_(e));
  } catch (err) {
    return ContentService.createTextOutput('error');
  } finally {
    try { lock.releaseLock(); } catch (ignored) {}
  }
}

function handle_(e) {
  var body = e && e.postData && e.postData.contents;
  if (!body || body.length > MAX_BODY) return 'rejected';
  var msg;
  try { msg = JSON.parse(body); } catch (err) { return 'rejected'; }
  if (!msg || msg.v !== 1 || typeof msg.batch !== 'string' || msg.batch.length > 64) return 'rejected';

  var props = PropertiesService.getScriptProperties();
  var today = Utilities.formatDate(new Date(), 'UTC', 'yyyy-MM-dd');
  if (props.getProperty('capDay') !== today) { props.setProperty('capDay', today); props.setProperty('capRows', '0'); }

  // A batch already stored is acknowledged again, so the app can drop it.
  var cache = CacheService.getScriptCache();
  if (cache.get('b_' + msg.batch)) return 'ok';

  var events = Array.isArray(msg.events) ? msg.events.slice(0, MAX_EVENTS) : [];
  var rows = [];
  var received = new Date();
  events.forEach(function (ev) {
    if (!ev || EVENT_TYPES.indexOf(ev.t) < 0) return;
    var data = {};
    Object.keys(ev).forEach(function (k) {
      if (k === 't' || k === 'ts') return;
      data[clean_(k, 40)] = typeof ev[k] === 'object' ? clean_(JSON.stringify(ev[k]), 1500) : clean_(ev[k], 300);
    });
    rows.push([received, clean_(msg.id, 40), clean_(msg.ver, 20), ev.t, clean_(ev.ts, 40), JSON.stringify(data)]);
  });

  var used = Number(props.getProperty('capRows') || 0);
  if (used + rows.length > DAILY_ROW_CAP) return 'ok'; // full for today: acknowledge so the app does not retry forever
  if (rows.length) {
    var sheet = sheet_('Events', ['received', 'installId', 'appVersion', 'type', 'clientTime', 'data']);
    var range = sheet.getRange(sheet.getLastRow() + 1, 1, rows.length, rows[0].length);
    // Plain text, so a value starting with = + - @ is never run as a formula. Column 1 stays a real date for purgeOld.
    range.offset(0, 1, rows.length, rows[0].length - 1).setNumberFormat('@');
    range.setValues(rows);
    props.setProperty('capRows', String(used + rows.length));
  }
  cache.put('b_' + msg.batch, '1', 21600);
  return 'ok';
}

function clean_(value, max) {
  var s = String(value === null || value === undefined ? '' : value).replace(/[\u0000-\u001f]/g, ' ').trim();
  return s.length > max ? s.substring(0, max) : s;
}

/** The Sheet this script was opened from, or one it creates the first time and remembers. */
function book_() {
  var active = SpreadsheetApp.getActiveSpreadsheet();
  if (active) return active;
  var props = PropertiesService.getScriptProperties();
  var id = props.getProperty('sheetId');
  if (id) return SpreadsheetApp.openById(id);
  var ss = SpreadsheetApp.create('WinGovernor telemetry');
  props.setProperty('sheetId', ss.getId());
  console.log('Created ' + ss.getUrl());
  return ss;
}

function sheet_(name, header) {
  var ss = book_();
  var sheet = ss.getSheetByName(name);
  if (!sheet) { sheet = ss.insertSheet(name); sheet.appendRow(header); sheet.setFrozenRows(1); }
  return sheet;
}

/** Run once from the editor to delete telemetry older than 90 days every night. */
function installRetentionTrigger() {
  ScriptApp.getProjectTriggers().forEach(function (t) { if (t.getHandlerFunction() === 'purgeOld') ScriptApp.deleteTrigger(t); });
  ScriptApp.newTrigger('purgeOld').timeBased().everyDays(1).atHour(3).create();
}

function purgeOld() {
  var sheet = book_().getSheetByName('Events');
  if (!sheet || sheet.getLastRow() < 2) return;
  var cutoff = new Date(Date.now() - RETENTION_DAYS * 86400000);
  var times = sheet.getRange(2, 1, sheet.getLastRow() - 1, 1).getValues();
  var old = 0;
  while (old < times.length && times[old][0] < cutoff) old++;   // rows are appended in time order
  if (old > 0) sheet.deleteRows(2, old);
}

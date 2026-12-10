import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { test } from 'node:test'

import { axiosCheck, runningAxios } from './axios-monitor.mjs'

const SCRIPT = fileURLToPath(new URL('./axios-monitor.mjs', import.meta.url))
const REPO = fileURLToPath(new URL('../..', import.meta.url))
const monitor = latest => spawnSync(process.execPath, [SCRIPT, latest], { cwd: REPO, encoding: 'utf8', env: { ...process.env, GITHUB_STEP_SUMMARY: '' } })

for (const [what, latest] of [['nothing, as when npm fails', ''], ['no version', 'npm error code E404']]) {
  test(`fails the run, and says it is unchecked, when npm gives ${what} for the latest axios`, () => {
    const run = monitor(latest)
    assert.equal(run.status, 1)
    assert.match(run.stdout, /^::error::/m)
    assert.doesNotMatch(run.stdout, /up to date/)
  })
}

const lock = version => ({ packages: { 'node_modules/axios': { version } } })
const manifest = range => ({ dependencies: { axios: range } })

test('the app runs the axios the lockfile resolves, not the range package.json asks for', () => {
  assert.equal(runningAxios(lock('1.20.0'), manifest('^1.16.1')), '1.20.0')
})

test('without a lockfile entry the range counts, its operator stripped', () => {
  assert.equal(runningAxios({ packages: {} }, manifest('^1.16.1')), '1.16.1')
  assert.equal(runningAxios({ packages: {} }, manifest('~1.16.1')), '1.16.1')
  assert.equal(runningAxios({ packages: {} }, manifest('>=1.16.1')), '1.16.1')
})

test('the newest axios on npm gives no warning and says axios is up to date', () => {
  const check = axiosCheck('1.20.0', '1.20.0')
  assert.equal(check.warning, null)
  assert.match(check.summary, /Axios is up to date at `1\.20\.0`/)
})

test('an older axios than the newest on npm warns, naming both', () => {
  const check = axiosCheck('1.16.1', '1.20.0')
  assert.equal(check.warning, 'New axios version available: 1.20.0 (the app runs 1.16.1)')
  assert.match(check.summary, /`1\.16\.1`/)
  assert.match(check.summary, /`1\.20\.0`/)
})

test('versions compare by number, not as text', () => {
  assert.equal(axiosCheck('1.9.0', '1.10.0').warning, 'New axios version available: 1.10.0 (the app runs 1.9.0)')
  assert.equal(axiosCheck('1.10.0', '1.9.0').warning, null)
})

test('the checklist matches a caret range and a lockfile, with no overrides step', () => {
  const { summary } = axiosCheck('1.16.1', '1.20.0')
  assert.doesNotMatch(summary, /overrides/)
  assert.match(summary, /npm install axios@1\.20\.0/)
})

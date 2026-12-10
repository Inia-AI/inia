import { appendFileSync, readFileSync } from 'node:fs'
import { pathToFileURL } from 'node:url'

export const runningAxios = (lockfile, manifest) =>
  lockfile.packages?.['node_modules/axios']?.version ?? manifest.dependencies.axios.replace(/^[^\d]+/, '')

const numbers = version => version.split(/[-+]/)[0].split('.').map(Number)

const isNewer = (candidate, current) => {
  const [a, b] = [numbers(candidate), numbers(current)]
  const differs = a.findIndex((part, index) => part !== b[index])
  return differs !== -1 && a[differs] > b[differs]
}

export function axiosCheck(running, latest) {
  const table = [
    '## Axios Dependency Monitor',
    '',
    '| | |',
    '|---|---|',
    `| **Version the app runs** | \`${running}\` |`,
    `| **Latest on npm** | \`${latest}\` |`,
    '',
  ]
  if (!isNewer(latest, running)) {
    return { warning: null, summary: [...table, `Axios is up to date at \`${running}\`. No action needed.`].join('\n') }
  }
  return {
    warning: `New axios version available: ${latest} (the app runs ${running})`,
    summary: [
      ...table,
      '### Action Required',
      '',
      'A new axios version is available. Before updating:',
      '',
      `1. Check the [axios releases](https://github.com/axios/axios/releases) for \`${latest}\``,
      '2. Verify it does NOT depend on `plain-crypto-js` or other suspicious packages',
      '3. Check [Socket.dev](https://socket.dev/npm/package/axios) for security analysis',
      `4. If safe: run \`npm install axios@${latest}\`, which moves the caret range in \`package.json\` and the version in \`package-lock.json\``,
    ].join('\n'),
  }
}

const VERSION = /^\d+\.\d+\.\d+(?:[-+][\w.-]+)?$/

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  const latest = (process.argv[2] ?? '').trim()
  if (!VERSION.test(latest)) {
    console.log(`::error::npm gave no axios version (${JSON.stringify(latest)}), so the check did not run. Run \`npm view axios version\` to see why.`)
    process.exit(1)
  }
  const readJson = file => JSON.parse(readFileSync(file, 'utf8'))
  const check = axiosCheck(runningAxios(readJson('package-lock.json'), readJson('package.json')), latest)
  if (check.warning) console.log(`::warning::${check.warning}`)
  console.log(check.summary)
  if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, `${check.summary}\n`)
}

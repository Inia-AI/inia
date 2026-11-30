export const browserCookies = (): [name: string, value: string][] =>
  document.cookie
    .split('; ')
    .filter(Boolean)
    .map(entry => {
      const separator = entry.indexOf('=')
      return [entry.slice(0, separator), entry.slice(separator + 1)]
    })

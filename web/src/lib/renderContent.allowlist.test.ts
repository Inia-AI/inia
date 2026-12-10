import { describe, expect, it } from 'vitest'
import { renderContent, withOwnOriginAddressesRelative } from './renderContent'
import allowlist from './fixtures/report-html-allowlist.json'

interface AllowlistCase {
  name: string
  html: string
  keep: string[]
  drop: string[]
  keepText?: string[]
  dropText?: string[]
}

const parse = (html: string) => new DOMParser().parseFromString(html, 'text/html')

describe('the report HTML allowlist the platform shares', () => {
  it.each((allowlist.cases as AllowlistCase[]).map(allowlistCase => [allowlistCase.name, allowlistCase] as const))(
    '%s',
    (_, allowlistCase) => {
      const sent = withOwnOriginAddressesRelative(allowlistCase.html.replaceAll('{origin}', window.location.origin))
      const rendered = parse(renderContent(sent))

      allowlistCase.keep.forEach(selector => expect(rendered.querySelector(selector), selector).not.toBeNull())
      allowlistCase.drop.forEach(selector => expect(rendered.querySelector(selector), selector).toBeNull())
      allowlistCase.keepText?.forEach(text => expect(rendered.body.textContent).toContain(text))
      allowlistCase.dropText?.forEach(text => expect(rendered.body.textContent).not.toContain(text))
    },
  )
})

describe('withOwnOriginAddressesRelative', () => {
  it('makes an image on the page’s own origin relative, so the platform keeps it, and leaves other addresses alone', () => {
    const origin = window.location.origin
    const html = `<p><img src="${origin}/api/v1/files/42?v=2" alt="a"><img src="https://tracker.example/p.gif"><a href="${origin}/reports">x</a></p>`

    expect(withOwnOriginAddressesRelative(html)).toBe(
      `<p><img src="/api/v1/files/42?v=2" alt="a"><img src="https://tracker.example/p.gif"><a href="${origin}/reports">x</a></p>`,
    )
  })
})

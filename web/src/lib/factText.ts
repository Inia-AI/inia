export function textWithoutSources(root: Node): string {
  const copy = root.cloneNode(true) as ParentNode & Node
  copy.querySelectorAll('fact_source').forEach(source => source.remove())
  return copy.textContent ?? ''
}

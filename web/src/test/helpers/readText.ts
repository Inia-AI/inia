/** The text of an element as it reads: its pieces are laid out apart, so they are joined with a space. */
export const readText = (element: Element | null | undefined): string => {
  const pieces = [...(element?.childNodes ?? [])].filter(node => node.nodeType !== Node.COMMENT_NODE).map(node => (node instanceof Element ? readText(node) : (node.textContent ?? '')))
  return pieces.map(piece => piece.replace(/\s+/g, ' ').trim()).filter(Boolean).join(' ')
}

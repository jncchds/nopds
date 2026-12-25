import { expect, it } from 'vitest'
import { pageTurn } from './readerKeys'

function press(key: string, html = '<p>text</p>', init: KeyboardEventInit = {}) {
  document.body.innerHTML = html
  let turn: ReturnType<typeof pageTurn>
  document.body.addEventListener('keydown', (e) => { turn = pageTurn(e) }, { once: true })
  document.body.firstElementChild!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init }))
  return turn
}

it('turns pages', () => {
  expect(['ArrowLeft', 'PageUp', 'ArrowRight', 'PageDown', ' ', 'a'].map((k) => press(k))).toEqual(['left', 'left', 'right', 'right', 'right', undefined])
})

it('leaves selecting, shortcuts, fields and buttons alone', () => {
  expect(press('ArrowRight', undefined, { shiftKey: true })).toBeUndefined()
  expect(press('ArrowLeft', undefined, { altKey: true })).toBeUndefined()
  expect(press('ArrowRight', '<input/>')).toBeUndefined()
  expect(press(' ', '<div contenteditable="true">x</div>')).toBeUndefined()
  expect(press(' ', '<button>x</button>')).toBeUndefined()
  expect(press('ArrowRight', '<button>x</button>')).toBe('right')
})

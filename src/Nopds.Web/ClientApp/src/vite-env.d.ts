/// <reference types="vite/client" />
/// <reference types="vite-plugin-pwa/react" />
/// <reference types="vite-plugin-pwa/info" />

declare module 'foliate-js/view.js'

declare module 'foliate-js/overlayer.js' {
  type Draw = (rects: unknown, options?: object) => SVGElement
  export class Overlayer {
    static highlight: Draw
    static outline: Draw
  }
}

declare module '*.css?inline' {
  const css: string
  export default css
}

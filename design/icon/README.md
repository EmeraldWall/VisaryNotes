# App icon

A V for Visary, made of two strokes: one of paper and one of highlighter.

All of it is drawn by `tools/design/logo.py`. Change the shapes there and run it, then run `node tools/design/logo-preview.js` for the pictures.

* `visary-icon.svg` is the icon with its background. Android uses the same shapes as vector drawables (`vn_icon_*.xml`).
* `visary-icon-monochrome.svg` is the themed icon of Android 13 and later, where the phone chooses the colour.
* `preview.png` shows both in the shapes launchers use, at 120, 48 and 72 pixels.
* `store-512.png` is the size Google Play asks for.

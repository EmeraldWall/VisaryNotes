# App icon

A page with a folded corner, on highlighter yellow. On it is a V for Visary, folded from a strip of white and yellow paper, with a stroke of the highlighter below. The page says document; the stroke says note.

Yellow because few apps use it, so the icon is found at once on a full home screen. The page and the V have to stay readable at 48 pixels, blurred and in grey; the last rows of `preview.png` show that.

All of it is drawn by `tools/design/logo.py`. Change the shapes there and run it, then run `node tools/design/logo-preview.js` for the pictures.

* `visary-icon.svg` is the icon with its background. Android uses the same shapes as vector drawables (`vn_icon_*.xml`).
* `visary-icon-monochrome.svg` is the themed icon of Android 13 and later, where the phone chooses the colour.
* `preview.png` shows both in the shapes launchers use, at 120, 48 and 72 pixels, and then small, blurred and in grey.
* `store-512.png` is the size Google Play asks for.

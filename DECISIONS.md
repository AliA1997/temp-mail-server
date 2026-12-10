# Decisions

1. **Email viewer loads remote images, CSS and fonts** (2026-12-10). The user reported "can't load images" as a bug, so this overrides the earlier review fix that blocked remote content to stop tracking pixels. Scripts stay blocked by the iframe sandbox and the CSP.
2. **Any element toggled with `hidden` needs `[hidden]{display:none !important}`**: a `display:` rule on the element's class silently overrides the attribute. That is what kept deleted emails on screen.

# Backend observations

The host embeds only src/index.html and replaces a version token. No extra asset
routes or history fallback are required for a self-contained hash-routed client.
The server authorizes each route and owns report files per session. The browser
cannot resume a list of past jobs via a discovery endpoint. Preserve the existing
in-page job lifetime. No confirmed backend defect or required change at intake.

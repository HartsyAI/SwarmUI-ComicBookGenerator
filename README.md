# SwarmUI-ComicBookGenerator
A custom SwarmUI extension to create AI comic pages

SwarmUI loads the editor after the session is ready for accounts with both `view_extension_tab_comicbookgenerator` and `comicbook_project`. If loading fails, reopen the **ComicBookGenerator** tab to retry. Layout updates also require `comicbook_layout`.

SwarmUI stores one comic project per account. Use **Save Project** and wait for **Saved** before reloading or closing the page. The editor also checks for changes every 30 seconds and when the browser tab becomes hidden. Opening an empty editor leaves storage untouched.

If a different tab saves first, copy your outstanding edits before reloading the current tab. SwarmUI rejects outdated saves to protect the newer project. Saving is unavailable when the server runs with `--no_persist`.

This editor is still in development. The project includes character data, story fields, page layouts and publication settings. Some editing tools, including AI generation and panel rendering, are incomplete.

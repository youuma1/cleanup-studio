# GitHub Pages

The site is static. In repository **Settings → Pages**, choose **Deploy from a branch**, select **main** and **/docs**, and save. This uses GitHub’s built-in Pages deployment. A repository workflow is unnecessary for this publishing mode. See the [GitHub Pages publishing source guide](https://docs.github.com/en/pages/getting-started-with-github-pages/configuring-a-publishing-source-for-your-github-pages-site).

The project site serves `docs/index.html` at [the project URL](https://youuma1.github.io/cleanup-studio/) and `docs/demo/index.html` at [the demo URL](https://youuma1.github.io/cleanup-studio/demo/). Keep internal site assets relative to their HTML file so they resolve under `/cleanup-studio/`. The demo inlines its CSS and JavaScript and uses sample data. Starting from the repository’s `ui/` directory, regenerate it with `.\node_modules\.bin\vite.cmd build --config demo/vite.config.mjs`.

The landing page links to published release assets. Update the fallback download URLs as part of release preparation. The actual publishing source is controlled by repository settings.

# Translating Cleanup Studio

The UI, native prompts and reports share UTF-8 dictionaries in `locales/`.
Start with `en.json`. Each key identifies a message. Edit only the value
on the right in your language file. Keep the keys in English order for review.

## Translate a message

1. Find the key in the UI or C# source to see where it appears. Keep buttons short.
2. Preserve numbered arguments such as `{0}` and `{1}`. You can reorder them.
   Keep product names, environment variables, file extensions and command flags intact.
3. Use plain text. Escape double quotes as `\"` and line breaks as `\n`.
   Leave out HTML, comments, duplicate keys and empty values.
4. Translate every plural form in a family, including `.one`, `.few`, `.many`
   and `.other`. Repeat the appropriate translation for unused forms.
   Check counts 0, 1, 2, 5, 11, 21 and 22 in context. The UI uses
   `Intl.PluralRules` to select the form.

For new messages add the same key to every dictionary. Use `t('Find')` in
Svelte or `L.T("Find")` in C#. Keep whole sentences together so translators
can change word order. Keep protocol values and JSON field names stable.

## Add a language

Copy `en.json` to a BCP 47 filename such as `it.json`. Register the tag and
native display name in `metadata.json` and add the tag to the language list in
`tests/LocalizationTests.cs`. Test explicit selection and Windows language
matching. The resolver tries parent tags before English. For a new Chinese
variant, also update the script checks in `src/Core/Locale.cs`. Traditional
Chinese users must never silently receive Simplified Chinese.

The .NET build runs `locales/pack.mjs` to embed Brotli resources. Only the
selected dictionary and English fallback are needed at runtime. The host
passes strings to WebView2 locally. Do not edit generated resources.

## Verify from the repository root

With the project's dependencies already restored, run in PowerShell

```powershell
npm.cmd --prefix ui run build
.\Test.ps1 -TestRoot (Join-Path $PWD '_testroot')
```

The full suite writes to the Windows clipboard. Save any important contents
before running it. The console harness runs `LocalizationTests` to compare source and embedded values,
keys, placeholders and plural families. They also check literal lookup keys
and visible text in Svelte markup. Review dynamic messages manually.

Select your language in Settings. Check a narrow window at high scaling,
keyboard help, confirmations and an offline HTML report. Include the language,
screens checked and any uncertain terminology in your contribution.

Rebuild the [browser demo](../CONTRIBUTING.md#browser-demo) and verify the language at 390 px and 1440 px.

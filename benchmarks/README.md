# Benchmark catalog

One manifest for each known public benchmark, grouped into packs by area (a folder each): what it measures, the metric, where
its data is, under which licence, how big it is, and whether Arena can run it. The page that explains it and lists them all is
[docs/benchmark-catalog.md](../docs/benchmark-catalog.md), made from these files.

- `<pack>/pack.yaml` names the pack. `<pack>/<benchmark>.yaml` is one benchmark.
- These are **catalog** manifests, not bundles: they hold no tasks and cannot be loaded under **Admin → Benchmarks**. A bundle of
  a set marked `runs` is made from the set you download with `tools/public-benchmarks.py`.
- `status` is one of `runs`, `convertible`, `needs-harness` and `external-score-only`
  ([what each means](../docs/benchmark-catalog.md#statuses)).
- `python3 tools/benchmark-catalog.py check` validates every manifest and that the page is current; `--write` renews the page;
  `build --out DIR` writes one zip for each pack (the release packs).

Facts were read on the date in `checked` from the source named in `sources` and `licence_from`. Where a fact could not be read,
the manifest says so instead of guessing.

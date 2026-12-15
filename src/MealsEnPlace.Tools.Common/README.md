# MealsEnPlace.Tools.Common

Class library shared by the offline tools (`MealsEnPlace.Tools.Dedup`, `MealsEnPlace.Tools.Ingest`). It has no dependencies and is never referenced by the API.

- `CanonicalNameNormalizer.cs`: pure string normalizer. Lowercases, strips prep words and brands, collapses plurals and sorts tokens. Dedup uses it to fold canonical ingredients. Ingest uses it to compare ingredient names when it picks the best recipe in a duplicate group (MEP-075).

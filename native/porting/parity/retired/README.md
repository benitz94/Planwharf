# Retired native behavior

Job 77a removes `PhoneOllama` from the native engine. `phone-ollama.json` retains
the original JavaScript results as historical evidence; it is no longer an active
native port or a parity requirement. The JavaScript engine itself is unchanged.

The Phone settings response deliberately omits `ollama`, and the native
`POST /api/settings/phone/ollama` route returns 404. Native screen comparison tests
assert those differences explicitly and continue to compare all other Phone
settings. `PhoneCrewTests` replaces local-reply, memory and probe coverage with
crew routing, owner authorization, failure handling and legacy-data preservation.

The old activation/handover diagnostics and their injected scenarios remain
historical porting tools, outside the running app's Phone path. Their fixtures
are still compared; they neither activate a local model nor supply app replies.

## What and why

<!-- Short description of the change and the problem it solves. Link the issue if any. -->

## Checklist

- [ ] The build compiles (`net10.0`, Jellyfin 12) without warnings
- [ ] `dotnet test` is green and new tests cover the change (always for engine and rating store)
- [ ] `dotnet format --verify-no-changes` is clean
- [ ] `node --test tests/web/ratings.test.cjs` is green when the change touches the web client
- [ ] Tried on a Jellyfin 12 server, Modern and Legacy layouts, when the change touches the server or the web client
- [ ] Commit titles are `<type>(<modules>): description`, written for users: the release notes are generated from them
- [ ] UI strings added in both English and Italian
- [ ] No outgoing network calls, no new dependencies without discussion

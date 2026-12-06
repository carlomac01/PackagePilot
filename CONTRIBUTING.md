# Contributing to PackagePilot

Thank you for helping improve PackagePilot.

## Licensing of contributions

PackagePilot is licensed under the [Apache License 2.0](LICENSE). Under section 5 of that licence, any
contribution you intentionally submit is licensed under the same terms, unless you explicitly state
otherwise.

Every commit must carry a **Developer Certificate of Origin** sign-off (<https://developercertificate.org>):

```
Signed-off-by: Your Name <your.email@example.com>
```

Add it with `git commit -s`. By signing off you confirm that you wrote the change, or otherwise have the
right to submit it under the project's licence.

## Original work only

- Do not copy code from Stack Overflow, blogs, other repositories or commercial products. Write your own
  implementation, or open an issue to discuss adding a properly licensed dependency.
- Do not submit material owned by your employer or a client unless you are authorised to.
- If you used an AI assistant, review its output for copied third-party code or licence headers before
  submitting, and mention it in the pull request.
- New dependencies need a licence review. Permissive licences (MIT, Apache-2.0, BSD, ISC, Zlib) are
  preferred. Copyleft, custom or unknown licences need maintainer approval. Update
  [DEPENDENCIES.md](DEPENDENCIES.md) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) in the same pull
  request.
- Images, icons and other assets must be original, or have a verified licence that permits
  redistribution. Record their source.

## Development

See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for setup, build and test instructions. In short:

```powershell
dotnet build PackagePilot.slnx
dotnet test --project tests/PackagePilot.Tests
```

## Pull request checklist

- [ ] The build has no warnings (warnings are errors).
- [ ] Unit tests were added or updated for behaviour changes, and they pass.
- [ ] UI changes were checked in the running app, in light and dark themes, and with keyboard only.
- [ ] Security-relevant changes (script generation, paths, process execution, downloads) are covered by tests.
- [ ] Documentation and the changelog are updated.
- [ ] Every commit is signed off (DCO).

## Code of conduct

Be respectful and constructive. Harassment of any kind is not tolerated.

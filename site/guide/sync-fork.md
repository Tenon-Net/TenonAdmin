# Syncing Upstream Updates (Fork)

Only teams that forked or cloned the full repository to customize the Vue or React frontend template need to sync upstream Git updates. If your project consumes only the backend kernel through NuGet packages, upgrade the package versions directly—no Git upstream merge is needed.

If you initially grabbed a plain file snapshot with a tool like `degit`, there is no Git history to merge against; port fixes manually by following the [Changelog](/changelog). Regardless of how you pull updates, always reconcile the API contract and run the verification checks afterward—a clean Git merge does not guarantee runtime compatibility.

## 1. Fork the Repository & Add the Upstream Remote

Fork [Tenon-Net/TenonAdmin](https://github.com/Tenon-Net/TenonAdmin) on GitHub, clone your fork locally, and add the official repository as `upstream`:

```bash
git clone https://github.com/<your-username>/TenonAdmin.git
cd TenonAdmin
git remote add upstream https://github.com/Tenon-Net/TenonAdmin.git
git remote -v
```

Confirm that the output lists both your `origin` and the official `upstream`. Run all following commands from the repository root.

## 2. Create Your Own Product Branch

In the official repository, `main` is the stable release branch and `dev` is the active development branch. Create your product branch from `main` or a specific release tag, and commit all business changes there instead of editing `main` directly:

```bash
git checkout -b my-product main
```

If you choose to track `dev`, keep in mind that it may contain work-in-progress changes that are still evolving.

## 3. Fetch & Merge Upstream Updates

Before merging, commit or stash any local work in progress and read the target version's [Changelog](/changelog), then fetch and merge:

```bash
git fetch upstream --tags
git merge upstream/main
```

To upgrade to a specific release instead, replace `upstream/main` with the release tag (for example `v1.2.0`). Prefer `merge` on shared team branches; `rebase` rewrites commit history and should only be used if your team explicitly agrees on it.

If conflicts occur, resolve your application source and configuration files first, regenerate the frontend API types, and then run through the verification checklist at the end.

## 4. Keep Merge Conflicts to a Minimum

### Place Business Code in Dedicated Extension Paths

Keeping business code in separate files instead of editing built-in framework files cuts upgrade conflicts sharply. Recommended paths for both frontend templates:

| Business Artifact | Vue Template (`web/`) | React Template (`web-react/`) |
| --- | --- | --- |
| Domain types | `web/src/types/<module>.ts` | `web-react/src/types/<module>.ts` |
| API wrappers | `web/src/api/<module>.ts` | `web-react/src/api/<module>.ts` |
| Business i18n | `web/src/locales/ext/<locale>/<module>.ts` | `web-react/src/locales/ext/<locale>/<module>.ts` |
| Business pages | `web/src/views/<module>/` | `web-react/src/views/<module>/` |

When you do need to modify built-in layouts, stores, or system-management views, keep changes localized and clearly commented so you can tell whether they are still needed during future merges. For React page conventions, also see [Build a React Page](/guide/frontend-page-react).

### Regenerate `schema.d.ts` Instead of Merging It by Hand

`schema.d.ts` is generated from the backend's OpenAPI specification, so do not resolve conflicts in it line by line. Start your backend (including your custom business endpoints), pick either side to clear the conflict state, and regenerate the file:

```bash
# Vue template (during git merge conflict resolution)
git checkout --ours web/src/api/schema.d.ts
npm --prefix web run gen:api
git add web/src/api/schema.d.ts

# React template
git checkout --ours web-react/src/api/schema.d.ts
npm --prefix web-react run gen:api
git add web-react/src/api/schema.d.ts
```

::: warning `--ours` Means the Opposite During `merge` vs. `rebase`
- During **`git merge`**, your branch is checked out: `--ours` is **your local code**, and `--theirs` is the incoming upstream code.
- During **`git rebase`**, Git checks out the upstream branch first and replays your commits on top of it: `--ours` is **the upstream code**, and `--theirs` is your own commit.

For `schema.d.ts`, `gen:api` immediately overwrites the file either way, so choosing a side only clears the conflict marker. When resolving conflicts in normal business source files, never blindly reuse a `merge` `--ours` command inside a `rebase`.
:::

## 5. Post-Merge Verification Checklist

After resolving conflicts and regenerating API types, verify everything in this order before committing the merge:

1. **Backend checks**: rebuild the solution and run your unit and integration tests.
2. **Frontend checks**: in the frontend template directory you use (`web/` or `web-react/`), run:

```bash
npm ci
npm run lint
npm run typecheck
npm run build
```

3. **Contract check**: confirm the regenerated `schema.d.ts` includes both newly added upstream endpoints and your own business endpoints.
4. **Runtime smoke test**: start both backend and frontend, sign in, and verify menus, standard-user permission checks, core CRUD flows, and file uploads.
5. **Version check**: if your product displays its version on the login page, verify that `version` in the frontend's `package.json` matches your own release versioning.

If you want to contribute general fixes or improvements back upstream, see [Contributing & Testing](/community/contributing).

# Breaking and retirement changes

Read this before changing an established default, retiring a language or save version, or
removing a compatibility path. These changes alter stories and saves that already exist, and they
cross the compiler, runtime, saves, tooling and player at once. The
[compatibility freeze](../../CONTRIBUTING.md#compatibility-freeze) decides whether a break is allowed.
This page covers how to deliver one safely. For syntax changes, also follow the
[language-change checklist](language-changes.md).

## Keep version differences contained

- Resolve version-specific meaning in one place, such as the compiler or a single rules object chosen
  when the story loads. Pass resolved behavior to the runtime instead of passing a version flag into core state, saves,
  replay evidence or tooling.
- Each new version check outside that boundary adds to the eventual removal. Call out such checks in
  review, along with the issue that will remove them.
- As features move to a new version, move their tests and fixtures with them. Keep a small, separate
  corpus for the old version rather than pinning the general corpus to it.

## Update the issue before implementation

If the plan changes, rewrite the issue's scope, acceptance criteria and dependencies before you start
work, and close or unblock superseded issues. A decision recorded only in a PR body or
comment leaves reviewers and agents checking against stale criteria. See
[project decision-making](issues.md#project-decision-making).

## Separate behavior changes from deletions

Changing what existing content means and deleting dead code produce the same symptoms: changed
goldens, budgets and replay output. In one PR, nobody can tell expected fallout from a regression.
Deliver them in this order, as separate PRs:

1. **Make the target explicit.** Pin every fixture, sample and generated manifest to the version that
   survives. Re-record any goldens that change, with project-lead approval, and explain every change.
2. **Change the meaning.** Change the default or reject the retired form. This is a small PR where
   changed expectations are intended and reviewed one by one.
3. **Delete one layer at a time.** For example: compiler, then runtime and state, then saves, then
   tooling and player. These PRs may delete tests for removed behavior but **must not change an
   expectation of a surviving test**, golden, hash or performance budget. If one changes, it is a bug
   in the deletion.

A single coordinated cutover may still be necessary so an old story cannot run under the wrong
meaning. If so, complete steps 1 and 2 first, and ship the cutover with every changed expectation listed
in the PR body.

## Keep the change self-contained

- Fix failures that are already present on `main`, such as a dependency advisory, in their own PR
  before opening the breaking change.
- Don't merge or stack unrelated PRs into the branch. Put performance work and tooling improvements in
  separate PRs.
- A failure in a removal PR is evidence of a regression. Find and state its root cause before
  changing anything in response.

## Changing test expectations

Existing tests are presumed correct. In a breaking-change PR:

- Do not weaken an assertion or raise a time, allocation or size budget to get CI green. If an
  expectation is legitimately invalid, replace it with the strongest check that still holds. State the
  root cause in the commit and PR body, and get project-lead approval.
- A difference that appears only in CI is a reproducibility finding. Record what varies by environment
  and why.
- Treat each changed golden, frozen hash or budget as a review item, with its reason in the PR.

## Origin

These rules come from the Talemark 1 retirement in
[#923](https://github.com/squid-farm/talewright/pull/923). It was one 170-file PR that combined the
omitted-version default change with deleting Talemark 1. By then, version checks appeared in 66
source files, including core state, saves and replay evidence. The test corpus had been pinned to the
retired version, and the issue still described a superseded plan. CI fixes then loosened a golden
assertion and reworked save decoding inside the same PR. Unrelated dependency and benchmark changes
were also added to the branch.

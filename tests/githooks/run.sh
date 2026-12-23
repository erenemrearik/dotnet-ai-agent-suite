#!/bin/sh
# Tests .githooks/pre-commit and .githooks/pre-push in a throw-away repository with a local bare
# remote. Usage: sh tests/githooks/run.sh. Exits non-zero when a case fails.
hooks=$(cd "$(dirname "$0")/../../.githooks" && pwd) || exit 1
# An inherited GIT_DIR or GIT_WORK_TREE would point every command below at the caller's repository.
unset $(git rev-parse --local-env-vars)
# Identity overrides would replace the user.email each case sets up.
unset GIT_AUTHOR_NAME GIT_AUTHOR_EMAIL GIT_AUTHOR_DATE GIT_COMMITTER_NAME GIT_COMMITTER_EMAIL GIT_COMMITTER_DATE
tmp=$(mktemp -d) || exit 1
trap 'rm -rf "$tmp"' EXIT

git init -q --bare "$tmp/remote.git"
git init -q -b main "$tmp/work"
cd "$tmp/work" || exit 1
git config user.name test
git config user.email "1+test@users.noreply.github.com"
git config commit.gpgsign false
git config tag.gpgsign false
git config advice.nestedTag false
git config core.autocrlf false
git config core.protectNTFS false  # lets the index hold a name with a colon
echo "readme" > README.md
echo "notes" > notes.txt
git add README.md notes.txt
git commit -qm "docs: start"
git remote add origin "$tmp/remote.git"
git push -q origin main
git config hooks.requireEmailSuffix "@users.noreply.github.com"
git config --add hooks.denyPushRef 'refs/heads/wip/*'
exclude='secret.txt
private/
:colon.txt'
printf '%s\n' "$exclude" > .git/info/exclude

Z=0000000000000000000000000000000000000000
O=$(git rev-parse origin/main)
failures=0

expect() { # expect <exit code> <name> <command...>
  want=$1; name=$2; shift 2
  "$@" > "$tmp/out.log" 2>&1
  got=$?
  if [ "$got" -eq "$want" ]; then
    echo "ok   $name"
  else
    echo "FAIL $name: expected exit $want, got $got"
    sed 's/^/     /' "$tmp/out.log"
    failures=$((failures + 1))
  fi
}
pre_commit() { sh "$hooks/pre-commit"; }
pre_push() { echo "$1 $2 $3 $4" | sh "$hooks/pre-push" origin "$tmp/remote.git"; }
branch() {
  rm -rf private secret.txt .gitignore
  git checkout -q -B "$1" "$O" || { echo "setup failed: cannot switch to $1"; exit 1; }
}

# pre-commit
branch pc
echo change >> README.md && git add README.md
expect 0 "pre-commit: an ordinary change" pre_commit
expect 1 "pre-commit: author email outside the suffix" env GIT_AUTHOR_EMAIL=me@example.com sh "$hooks/pre-commit"
echo secret > secret.txt && git add -f secret.txt
expect 1 "pre-commit: a path from .git/info/exclude" pre_commit
mkdir -p "$tmp/template/info" && echo '!secret.txt' > "$tmp/template/info/exclude"
expect 1 "pre-commit: a git init template cannot unexclude a path" \
  env GIT_TEMPLATE_DIR="$tmp/template" sh "$hooks/pre-commit"
expect 1 "pre-commit: git commit runs the hook" git -c core.hooksPath="$hooks" commit -qm "docs: secret"
echo "secret.txt" > .gitignore
expect 1 "pre-commit: the same path also in .gitignore" pre_commit
echo '!secret.txt' > .gitignore
expect 1 "pre-commit: GIT_DIR does not let .gitignore unexclude a path" \
  env GIT_DIR="$PWD/.git" GIT_WORK_TREE="$PWD" sh "$hooks/pre-commit"
git rm -q --cached secret.txt
echo "notes.txt" >> .git/info/exclude
expect 0 "pre-commit: an excluded path that is tracked but unchanged" pre_commit
printf '%s\n' "$exclude" > .git/info/exclude
git commit -qm "docs: change"

# pre-push: commits
expect 0 "pre-push: an ordinary commit" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"

branch leak
mkdir -p private && echo secret > private/key.txt && git add -f private/key.txt && git commit -qm "docs: add"
git rm -q --cached private/key.txt && git commit -qm "docs: remove"
expect 1 "pre-push: an excluded path in an intermediate commit" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"

branch untrack
git rm -q --cached notes.txt && git commit -qm "docs: stop tracking notes"
echo "notes.txt" >> .git/info/exclude
expect 0 "pre-push: deleting a path that is now excluded" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
rm -f notes.txt
printf '%s\n' "$exclude" > .git/info/exclude

branch stale
echo secret > secret.txt && git add -f secret.txt && git commit -qm "docs: private"
git update-ref refs/remotes/origin/stale HEAD
echo more >> README.md && git commit -qam "docs: on top"
expect 1 "pre-push: a stale tracking ref does not hide history of a new ref" pre_push refs/heads/stale "$(git rev-parse HEAD)" refs/heads/stale "$Z"

# Someone else's commit that is already on the remote.
branch published
echo more >> README.md && git -c user.email=other@example.com commit -qam "docs: from a contributor"
theirs=$(git rev-parse HEAD)
expect 1 "pre-push: a foreign email that is not on the remote yet" pre_push refs/tags/v0 "$theirs" refs/tags/v0 "$Z"
git push -q origin "$theirs:refs/heads/published"
expect 0 "pre-push: a new tag on a commit the remote already has" pre_push refs/tags/v0 "$theirs" refs/tags/v0 "$Z"
expect 1 "pre-push: an unreachable remote gets the whole history checked" \
  sh -c "echo 'refs/tags/v0 $theirs refs/tags/v0 $Z' | sh '$hooks/pre-push' origin '$tmp/missing.git'"
echo more >> README.md && git -c user.email=other@example.com commit -qam "docs: on top"
expect 1 "pre-push: a new commit on top of a published one" pre_push refs/tags/v0 "$(git rev-parse HEAD)" refs/tags/v0 "$Z"

branch replaced
echo more >> README.md && echo secret > secret.txt && git add README.md && git add -f secret.txt && git commit -qm "docs: private"
private=$(git rev-parse HEAD)
git rm -q --cached secret.txt && git commit -q --amend -m "docs: private"
git replace "$private" HEAD || { echo "setup failed: git replace"; exit 1; }
expect 1 "pre-push: a replace ref does not hide a private file" pre_push refs/heads/main "$private" refs/heads/main "$O"
git replace -d "$private" > /dev/null

echo secret > secret.txt
GIT_INDEX_FILE="$tmp/orphan-index" git update-index --add secret.txt
root=$(git commit-tree "$(GIT_INDEX_FILE="$tmp/orphan-index" git write-tree)" -m "docs: orphan")
expect 1 "pre-push: an excluded path in a root commit with log.showRoot=false" \
  env GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=log.showRoot GIT_CONFIG_VALUE_0=false \
  sh -c "echo 'refs/heads/orphan $root refs/heads/orphan $Z' | sh '$hooks/pre-push' origin x"

branch attributed
echo more >> README.md && git commit -qam "docs: change" -m "Co-Authored-By: Claude <noreply@anthropic.com>"
expect 1 "pre-push: an AI co-author trailer" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"

branch email
echo more >> README.md && git -c user.email=me@example.com commit -qam "docs: change"
expect 1 "pre-push: a commit email outside the suffix" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
tree=$(git rev-parse "$O^{tree}")
empty=$(printf 'tree %s\nparent %s\nauthor a <> 1700000000 +0000\ncommitter c <1+test@users.noreply.github.com> 1700000000 +0000\n\ndocs: change\n' \
  "$tree" "$O" | git hash-object -t commit -w --stdin)
expect 1 "pre-push: an empty author email" pre_push refs/heads/main "$empty" refs/heads/main "$O"

# pre-push: refs and tags
expect 1 "pre-push: a ref in hooks.denyPushRef" pre_push refs/heads/wip/x "$O" refs/heads/wip/x "$Z"
expect 0 "pre-push: deleting a ref in hooks.denyPushRef" pre_push "(delete)" "$Z" refs/heads/wip/x "$O"
git tag -a v1 -m "release" "$O"
expect 0 "pre-push: an annotated tag on a pushed commit" pre_push refs/tags/v1 "$(git rev-parse v1)" refs/tags/v1 "$Z"
blob=$(git rev-parse "$O:README.md")
expect 1 "pre-push: a blob pushed to a tag by id" pre_push "$blob" "$blob" refs/tags/archive "$Z"
git -c user.email=me@example.com tag -a inner -m "inner" "$O"
git tag -a outer -m "outer" inner
expect 1 "pre-push: a bad tagger inside a nested tag" pre_push refs/tags/outer "$(git rev-parse outer)" refs/tags/outer "$Z"
git -c user.email=me@example.com tag -a fake -m "notes
tagger Someone <1+test@users.noreply.github.com> 1700000000 +0000" "$O"
expect 1 "pre-push: a tagger line inside a tag message" pre_push refs/tags/fake "$(git rev-parse fake)" refs/tags/fake "$Z"
expect 1 "pre-push: an unknown remote commit fails closed" pre_push refs/heads/main "$O" refs/heads/main 1111111111111111111111111111111111111111

# Paths and names that are awkward to parse. The index takes names this filesystem may not.
branch awkward
blob=$(echo secret | git hash-object -w --stdin)
git update-index --add --cacheinfo "100644,$blob,:colon.txt"
expect 1 "pre-commit: an excluded path that starts with a colon" pre_commit
git commit -q -m "docs: colon"
expect 1 "pre-push: an excluded path that starts with a colon" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
branch case
git update-index --add --cacheinfo "100644,$blob,SECRET.TXT"
git config core.ignoreCase true
expect 1 "pre-commit: core.ignoreCase=true matches another case" pre_commit
git config core.ignoreCase false
expect 0 "pre-commit: core.ignoreCase=false keeps case apart" pre_commit
git commit -q -m "docs: case"
git config core.ignoreCase true
expect 1 "pre-push: core.ignoreCase=true matches another case" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
git config core.ignoreCase false
expect 0 "pre-push: core.ignoreCase=false keeps case apart" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
git update-index --force-remove SECRET.TXT
branch tabs
echo more >> README.md && git add README.md
git -c user.name="$(printf 'a\tb')" commit -qm "docs: tab in a name"
expect 0 "pre-push: a tab in an author name" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"
echo more >> README.md && git add README.md
GIT_COMMITTER_EMAIL=me@example.com git -c user.name="$(printf 'a\tb')" commit -qm "docs: tab and email"
expect 1 "pre-push: a bad committer email after a tab in a name" pre_push refs/heads/main "$(git rev-parse HEAD)" refs/heads/main "$O"

# The tracked hooks must be executable, or Git skips them on Linux and macOS.
not_executable() {
  git -C "$hooks" ls-files -s -- . | awk '$1 != "100755" { print; bad = 1 } END { exit bad }'
}
expect 0 "the hooks are tracked as executable" not_executable

echo "$failures failed"
[ "$failures" -eq 0 ]

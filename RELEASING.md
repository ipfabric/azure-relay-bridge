# Release the IP Fabric build of azbridge

This fork publishes its own builds as GitHub Releases. A tag starts the build, the workflow
creates a draft release, and a maintainer publishes it.

## Before you tag

- Tag only a commit on `master`. GitHub runs the workflow file stored at the tagged commit, so a
  `v*` tag on an older commit or on an upstream commit runs that commit's release steps.
- Do not push upstream tags to this fork, and do not run `git push --tags`.
- Name the tag `v<upstream version>-ipfabric.<n>`, for example `v0.16.1-ipfabric.2`. The packages
  take only `0.16.1` from the tag. The build number `<n>` appears in the tag and in the release
  URL, not in the file names.

## Create the draft

1. Create an annotated tag and push it by name.

    ```bash
    git tag -a v0.16.1-ipfabric.2 -m "IP Fabric build 2 of azbridge 0.16.1" origin/master
    git push origin v0.16.1-ipfabric.2
    ```

2. Wait for the `Main and Release CI Build` run of the tag. Its release job signs build provenance
   for every file, verifies it, and creates the draft release.

If the release job fails, fix the cause and run the job again. Each run replaces the draft.

## Publish

Publishing makes the release immutable. Its files and its tag can no longer change.

1. Verify that the run is green. Do not publish while a run for the tag is in progress.
2. Verify that the draft holds the files and the SHA-256 checksums that the run summary lists.

    ```bash
    gh release view v0.16.1-ipfabric.2 --json assets --jq '.assets[] | "\(.digest)  \(.name)"'
    ```

3. Test the Linux build from the draft.
4. Publish the draft.

    ```bash
    gh release edit v0.16.1-ipfabric.2 --draft=false
    ```

A release tag cannot be moved or deleted. If a build is wrong, delete its draft and tag the fixed
commit with the next build number.

## Verify a published file

Replace the file name and the tag.

```bash
gh attestation verify azbridge.0.16.1.linux-x64.tar.gz \
  --repo ipfabric/azure-relay-bridge \
  --cert-identity https://github.com/ipfabric/azure-relay-bridge/.github/workflows/main-ci-build.yml@refs/tags/v0.16.1-ipfabric.2 \
  --deny-self-hosted-runners
```

The `--cert-identity` value ties the file to the release workflow and to the tag. Without it, a
file that any workflow in this repository built on any branch also passes.

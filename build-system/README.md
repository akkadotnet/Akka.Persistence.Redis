# Azure Pipelines build files

Azure DevOps runs Linux and Windows pull request validation from `pr-validation.yaml`.

## Publishing NuGet packages

Pushing an annotated version tag triggers the [Publish NuGet](../.github/workflows/publish_nuget.yml) GitHub Actions workflow. It uses the `publish` environment and `NUGET_USER` secret to sign in to NuGet.org with trusted publishing. The workflow publishes the packages and creates the GitHub release with the package files attached. Tags with a prerelease suffix create GitHub prereleases.

To publish an existing tag from the maintenance branch or retry a release, run **Publish NuGet** from `dev` in GitHub Actions and enter the tag. The workflow checks out that tag and builds its packages.

#!/bin/sh
# https://github.com/dotnet-outdated/dotnet-outdated
set -e # exit on error

if ! git diff --cached --quiet; then
  echo "Aborted: staged changes detected in git"
  exit 1
fi

if ! command -v dotnet-outdated
then
	# https://github.com/dotnet-outdated/dotnet-outdated
	dotnet tool install --global dotnet-outdated-tool
fi

dotnet outdated --version-lock Major --upgrade

if git diff --quiet \
  Directory.Build.props \
  WasteCaseIntakeProcessor/WasteCaseIntakeProcessor.csproj \
  WasteCaseIntakeProcessor.Test/WasteCaseIntakeProcessor.Test.csproj \
  WasteCaseIntakeProcessor.IntegrationTests/WasteCaseIntakeProcessor.IntegrationTests.csproj \
  ; then
  echo "No package updates available, nothing to do"
  exit 0
fi

echo "Running regression tests..."
dotnet test

echo "Committing upgrades..."
git commit --include \
--include Directory.Build.props \
--include WasteCaseIntakeProcessor/WasteCaseIntakeProcessor.csproj \
--include WasteCaseIntakeProcessor.Test/WasteCaseIntakeProcessor.Test.csproj \
--include WasteCaseIntakeProcessor.IntegrationTests/WasteCaseIntakeProcessor.IntegrationTests.csproj \
--message "chore: Dependency upgrades (nuget)"

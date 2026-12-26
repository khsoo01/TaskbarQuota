# Run only in a disposable checkout. Leave unexpected conflicts for review.
param([Parameter(Mandatory)][string]$Tag, [Parameter(Mandatory)][string]$Commit)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Tag -cnotmatch '^v(\d+\.\d+\.\d+)$') { throw 'Unexpected release tag' }
$next = $Matches[1]
$project = 'src/TaskbarQuota.App/TaskbarQuota.App.csproj'
$current = [version]([xml](Get-Content $project -Raw)).SelectSingleNode('//PropertyGroup/Version').InnerText
if ($current.Revision -lt 0) { throw 'Expected a four-part custom version' }
if ([version]$next -le $current) {
    Write-Host "No update needed ($Tag, custom $current)"
    return
}
if (git status --porcelain) { throw 'Expected a clean checkout' }
$base = git merge-base HEAD $Commit
if ((git rev-parse HEAD) -eq $base) { throw 'Expected a fork merge base' }
$old = $current.ToString(3)
function Set-ReleaseVersion([string]$text, [string]$from, [string]$to) {
    foreach ($key in 'Version','AssemblyVersion','FileVersion') {
        $v = if ($key -eq 'Version') { $from } else { "$from.0" }
        $pattern = "<$key>$([regex]::Escape($v))</$key>"
        if ([regex]::Matches($text,$pattern).Count -ne 1) { throw "Unexpected upstream $key" }
        $text = $text -creplace $pattern, "<$key>$to</$key>"
    }
    return $text
}

$PSNativeCommandUseErrorActionPreference = $false
git merge --no-ff --no-commit $Commit
$code = $LASTEXITCODE
$PSNativeCommandUseErrorActionPreference = $true
$conflicts = @(git diff --name-only --diff-filter=U)
if ($code -ne 0 -and !$conflicts.Count) { throw 'Merge failed' }
foreach ($file in $conflicts) {
    if ($file -eq 'README.md') {
        git checkout --ours -- README.md
    } elseif ($file -eq $project) {
        # Redo the three-way merge with only the version fields normalized.
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())
        New-Item -ItemType Directory $tmp | Out-Null
        $orig = (git show ":1:$project") -join "`n"
        $ours = (git show ":2:$project") -join "`n"
        $theirs = (git show ":3:$project") -join "`n"
        Set-Content "$tmp/base" (Set-ReleaseVersion $orig $old "$current") -Encoding utf8NoBOM
        Set-Content "$tmp/ours" $ours -Encoding utf8NoBOM
        Set-Content "$tmp/theirs" (Set-ReleaseVersion $theirs $next "$current") -Encoding utf8NoBOM
        git merge-file "$tmp/ours" "$tmp/base" "$tmp/theirs"
        Copy-Item "$tmp/ours" $project
    } else {
        throw "Manual merge required in $file"
    }
    git add -- $file
}
git restore --source=HEAD --staged --worktree -- README.md
git show "$Commit`:README.md" > README.upstream.md
$text = Get-Content $project -Raw
foreach ($key in 'Version','AssemblyVersion','FileVersion') {
    $field = "<$key>$current</$key>"
    if (!$text.Contains($field)) { throw "Review $key before releasing" }
    $text = $text.Replace($field, "<$key>$next.1</$key>")
}
Set-Content $project $text -Encoding utf8NoBOM -NoNewline
git add -- README.upstream.md $project
if (git diff --cached --name-only HEAD -- .github/workflows tools/Merge-Upstream.ps1) {
    throw 'Automation changed. Review manually.'
}
git commit -m "Merge upstream $Tag for TaskbarQuota Custom $next.1"
git branch sync-candidate HEAD
git bundle create candidate.bundle refs/heads/sync-candidate
"sha=$(git rev-parse HEAD)" >> $env:GITHUB_OUTPUT
"tag=$Tag.1" >> $env:GITHUB_OUTPUT

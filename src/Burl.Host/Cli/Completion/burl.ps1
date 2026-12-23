# PowerShell completion for burl

Register-ArgumentCompleter -Native -CommandName 'burl', 'burl.exe' -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)

    $commonOptions = [ordered]@{
        '--browser' = 'Open in the default browser instead of a window'
        '--port'    = 'Listen on a fixed port'
        '--help'    = 'Show help and usage information'
        '-h'        = 'Show help and usage information'
    }

    function New-Completion([string] $text, [string] $tooltip, [string] $type) {
        [System.Management.Automation.CompletionResult]::new($text, $text, $type, $tooltip)
    }

    function Get-Options([System.Collections.IDictionary] $options) {
        foreach ($name in $options.Keys) {
            if ($name.StartsWith($wordToComplete, [System.StringComparison]::Ordinal)) {
                New-Completion $name $options[$name] 'ParameterName'
            }
        }
    }

    function Get-Values([string[]] $values, [string] $tooltip) {
        foreach ($value in $values) {
            if ($value.StartsWith($wordToComplete, [System.StringComparison]::Ordinal)) {
                New-Completion $value $tooltip 'ParameterValue'
            }
        }
    }

    function Get-RevisionNames {
        @('HEAD') + @(git --no-optional-locks for-each-ref --format='%(refname:short)' refs/heads refs/tags refs/remotes 2>$null)
    }

    function Get-Revisions {
        Get-Values (Get-RevisionNames) 'Revision'
    }

    function Get-RevisionExpressions([switch] $Exclusions) {
        $prefix = ''
        if ($Exclusions -and $wordToComplete.StartsWith('^')) {
            $prefix = '^'
        }
        elseif ($wordToComplete.Contains('..')) {
            $prefix = $wordToComplete.Substring(0, $wordToComplete.LastIndexOf('..') + 2)
        }
        Get-Values @(Get-RevisionNames | ForEach-Object { $prefix + $_ }) 'Revision'
    }

    function Get-Files {
        [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete)
    }

    # The value of -L after its last comma is the word to complete when it is not quoted: '3,5:s' parses as an array.
    function Get-LineRanges {
        $quote = if ($wordToComplete -match "^['`"]") { $wordToComplete[0] } else { '' }
        $typed = $wordToComplete.Trim("'", '"')
        if ($typed -notmatch '^(?<range>[0-9,+-]*):(?<file>.*)$') {
            return
        }
        $range = $Matches['range']
        $prefix = $Matches['file']
        foreach ($file in [System.Management.Automation.CompletionCompleters]::CompleteFilename($prefix)) {
            $path = $file.CompletionText
            if ($path -match "^'(?<inner>.*)'$") {
                $path = $Matches['inner'] -replace "''", "'"
            }
            if (-not $prefix.StartsWith('.')) {
                $path = $path -replace '^\.[\\/]', ''
            }
            $text = "$range`:$path"
            if ($quote -ne '' -or $text.Contains(' ')) {
                $text = "'" + $text.Replace("'", "''") + "'"
            }
            New-Completion $text $file.ToolTip $file.ResultType
        }
    }

    $words = @($commandAst.CommandElements |
        Where-Object { $_.Extent.EndOffset -lt $cursorPosition -or ($_.Extent.EndOffset -eq $cursorPosition -and $wordToComplete -eq '') } |
        Select-Object -Skip 1 |
        ForEach-Object { $_.Extent.Text })

    if ($words.Count -gt 0 -and $words[-1] -eq '--port') {
        return
    }

    if ($words.Count -gt 1 -and $words[-1] -eq '-L' -and $words[0] -eq 'log') {
        Get-LineRanges
        return
    }

    $command = ''
    $positional = 0
    $separator = $false
    for ($i = 0; $i -lt $words.Count; $i++) {
        $word = $words[$i]
        if ($separator) {
            $positional++
        }
        elseif ($word -eq '--port' -or $word -eq '-L') {
            $i++
        }
        elseif ($word -eq '--') {
            $separator = $true
        }
        elseif ($word.StartsWith('-')) {
        }
        elseif ($command -eq '') {
            $command = $word
        }
        else {
            $positional++
        }
    }

    switch ($command) {
        '' {
            if ($wordToComplete.StartsWith('-')) {
                Get-Options ($commonOptions + [ordered]@{ '--version' = 'Show version information' })
            }
            else {
                Get-Values @('diff') 'Show the Changes view, or two revisions in the Compare view, of the repository in the current directory'
                Get-Values @('log') 'Show the History view of the repository in the current directory'
                Get-Values @('show') 'Show a commit in the History view of the repository in the current directory'
                Get-Values @('blame') 'Show a file of the repository in the current directory with the commit of each line'
                Get-Values @('difftool') 'Compare two files in a window of their own and wait until it is closed'
                Get-Values @('completion') 'Print the shell completion script'
                Get-Files
            }
        }
        'diff' {
            if ($separator) {
                Get-Files
            }
            elseif ($wordToComplete.StartsWith('-')) {
                Get-Options ([ordered]@{
                        '--staged' = 'Focus on staged changes (index vs HEAD)'
                        '--cached' = 'Focus on staged changes (index vs HEAD)'
                    } + $commonOptions)
            }
            elseif ($positional -eq 0) {
                Get-RevisionExpressions
                Get-Files
            }
            else {
                Get-Files
            }
        }
        'log' {
            if ($separator) {
                Get-Files
            }
            elseif ($wordToComplete.StartsWith('-')) {
                Get-Options ([ordered]@{ '-L' = 'Show the history of a range of lines of a file (start,end:file)' } + $commonOptions)
            }
            else {
                Get-RevisionExpressions -Exclusions
                Get-Files
            }
        }
        'blame' {
            if (-not $separator -and $wordToComplete.StartsWith('-')) {
                Get-Options $commonOptions
            }
            elseif ($positional -eq 0) {
                Get-Files
            }
        }
        'difftool' {
            if (-not $separator -and $wordToComplete.StartsWith('-')) {
                Get-Options $commonOptions
            }
            elseif ($positional -lt 2) {
                Get-Files
            }
        }
        'show' {
            if ($wordToComplete.StartsWith('-')) {
                Get-Options $commonOptions
            }
            elseif ($positional -eq 0 -and -not $separator) {
                Get-Revisions
            }
        }
        'completion' {
            if ($wordToComplete.StartsWith('-')) {
                Get-Options $commonOptions
            }
            elseif ($positional -eq 0) {
                Get-Values @('zsh', 'bash', 'powershell') 'Shell'
            }
        }
    }
}

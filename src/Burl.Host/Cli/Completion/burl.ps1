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

    function Get-RevisionExpressions {
        $prefix = ''
        if ($wordToComplete.StartsWith('^')) {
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

    $words = @($commandAst.CommandElements |
        Where-Object { $_.Extent.EndOffset -lt $cursorPosition -or ($_.Extent.EndOffset -eq $cursorPosition -and $wordToComplete -eq '') } |
        Select-Object -Skip 1 |
        ForEach-Object { $_.Extent.Text })

    if ($words.Count -gt 0 -and $words[-1] -eq '--port') {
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
        elseif ($word -eq '--port') {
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
                Get-Values @('diff') 'Show the Changes view of the repository in the current directory'
                Get-Values @('log') 'Show the History view of the repository in the current directory'
                Get-Values @('show') 'Show a commit in the History view of the repository in the current directory'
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
                Get-Revisions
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
                Get-Options $commonOptions
            }
            else {
                Get-RevisionExpressions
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

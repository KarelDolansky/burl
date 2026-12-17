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

    function Get-Revisions {
        $revisions = @('HEAD') + @(git --no-optional-locks for-each-ref --format='%(refname:short)' refs/heads refs/tags refs/remotes 2>$null)
        Get-Values $revisions 'Revision'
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

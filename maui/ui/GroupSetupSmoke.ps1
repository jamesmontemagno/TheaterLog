param(
    [Parameter(Mandatory = $true)][string]$Adb,
    [Parameter(Mandatory = $true)][string]$Serial,
    [Parameter(Mandatory = $true)][string]$Package
)

$ErrorActionPreference = "Stop"
if ($Package -eq "com.refractored.theaterlog") {
    throw "Run against a separately installed test package, not the personal diary app."
}

function Device {
    $result = & $Adb -s $Serial @args
    if ($LASTEXITCODE -ne 0) { throw "adb failed: $args" }
    return $result
}

function Tree {
    Device shell uiautomator dump /sdcard/theaterlog-group-test.xml | Out-Null
    return [xml]((Device exec-out cat /sdcard/theaterlog-group-test.xml) -join "`n")
}

function Wait-Node([string]$XPath) {
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        $node = (Tree).SelectSingleNode($XPath)
        if ($node -and $node.package -eq $Package) { return $node }
        Start-Sleep -Milliseconds 400
    }
    throw "Missing accessible UI node in ${Package}: $XPath"
}

function Tap($Node) {
    if ($Node.bounds -notmatch '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') { throw "Invalid bounds" }
    Device shell input tap ([int](([int]$Matches[1] + [int]$Matches[3]) / 2)) ([int](([int]$Matches[2] + [int]$Matches[4]) / 2)) | Out-Null
}

function Type-Into([string]$XPath, [string]$Text) {
    Tap (Wait-Node $XPath)
    Device shell input text $Text | Out-Null
    Device shell input keyevent 4 | Out-Null
}

function Assert-EmptyValue([string]$Placeholder) {
    $entry = Wait-Node "(//node[@class='android.widget.EditText'])[2]"
    if ($entry.text -ne "" -and $entry.text -ne $Placeholder) {
        throw "Expected empty mode-specific input, got '$($entry.text)'."
    }
    Wait-Node "//node[@class='android.widget.EditText' and @text='Alex']" | Out-Null
}

try {
    # Start on a fresh Create/Join screen with an active, non-demo test identity and no circle.
    Wait-Node "//node[@text='Create circle' and @enabled='false']" | Out-Null
    Type-Into "(//node[@class='android.widget.EditText'])[1]" "Alex"
    Type-Into "(//node[@class='android.widget.EditText'])[2]" "MovieClub"
    Wait-Node "//node[@text='Create circle' and @enabled='true']" | Out-Null

    Tap (Wait-Node "//node[@text='Join']")
    Wait-Node "//node[@text='Join circle' and @enabled='false']" | Out-Null
    Assert-EmptyValue "From the circle owner"
    Type-Into "(//node[@class='android.widget.EditText'])[2]" "ABCD1234"
    Wait-Node "//node[@text='Join circle' and @enabled='true']" | Out-Null

    Tap (Wait-Node "//node[@text='Create']")
    Wait-Node "//node[@text='Create circle' and @enabled='false']" | Out-Null
    Assert-EmptyValue "Friday night regulars"
    Type-Into "(//node[@class='android.widget.EditText'])[2]" "FilmFriends"
    Wait-Node "//node[@text='Create circle' and @enabled='true']" | Out-Null
    Write-Output "PASS: switching modes clears the value, preserves the display name and updates submit enablement."
}
finally {
    Device shell rm -f /sdcard/theaterlog-group-test.xml | Out-Null
}

param(
    [Parameter(Mandatory = $true)][string]$Adb,
    [Parameter(Mandatory = $true)][string]$Serial,
    [string]$Package = "com.refractored.theaterlog.wishlisttest"
)

$ErrorActionPreference = "Stop"
if ($Package -eq "com.refractored.theaterlog") {
    throw "Run against a separately installed demo package, not the personal diary app."
}

function Device {
    $result = & $Adb -s $Serial @args
    if ($LASTEXITCODE -ne 0) { throw "adb failed: $args" }
    return $result
}

function Tree {
    Device shell uiautomator dump /sdcard/theaterlog-wishlist-test.xml | Out-Null
    $xml = (Device exec-out cat /sdcard/theaterlog-wishlist-test.xml) -join "`n"
    return [xml]$xml
}

function Wait-Node([string]$XPath) {
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        $node = (Tree).SelectSingleNode($XPath)
        if ($node) { return $node }
        Start-Sleep -Milliseconds 400
    }
    throw "Missing accessible UI node: $XPath"
}

function Bounds($Node) {
    if ($Node.bounds -notmatch '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') { throw "Invalid bounds" }
    return @([int]$Matches[1], [int]$Matches[2], [int]$Matches[3], [int]$Matches[4])
}

function Tap($Node) {
    $rect = Bounds $Node
    Device shell input tap ([int](($rect[0] + $rect[2]) / 2)) ([int](($rect[1] + $rect[3]) / 2)) | Out-Null
}

function Launch {
    Device shell am force-stop $Package | Out-Null
    Device shell monkey -p $Package -c android.intent.category.LAUNCHER 1 | Out-Null
    Wait-Node "//node[@text='Watched' and @checkable='true']" | Out-Null
}

$originalScale = ((Device shell settings get system font_scale) -join "").Trim()
try {
    Launch
    Tap (Wait-Node "//node[@text='Wishlist' and @checkable='true']")
    Wait-Node "//node[@text='Wishlist' and @checked='true']" | Out-Null
    $card = Wait-Node "//node[contains(@content-desc,'Shared by ') and @clickable='true']"
    if ($card.'content-desc' -notmatch '\d{4}') { throw "Wishlist card has no accessible release year." }
    foreach ($member in @("Sam", "Priya", "Jordan")) {
        if (-not $card.'content-desc'.Contains($member)) { throw "Missing accessible member: $member" }
    }
    if ($card.'content-desc' -notmatch 'Seen by 3 crew members Viewers: You, Sam, Priya') {
        throw "Circle card is missing current and complete crew viewing attribution."
    }
    Tap $card
    Wait-Node "//node[@text='Private wishlist']" | Out-Null
    Tap (Wait-Node "//node[@content-desc='Save to private wishlist']")
    Wait-Node "//node[@content-desc='Remove from private wishlist']" | Out-Null
    Tap (Wait-Node "//node[@text='Share wishlist movie with Movie Night Crew']")
    Wait-Node "//node[@text='Shared with your circle']" | Out-Null
    Tap (Wait-Node "//node[starts-with(@text,'Remove from ') and contains(@text,'wishlist')]")
    Wait-Node "//node[@text='Private wishlist']" | Out-Null
    Wait-Node "//node[@content-desc='Remove from private wishlist']" | Out-Null
    Device shell input keyevent 4 | Out-Null
    Tap (Wait-Node "//node[@text='Watched' and @checkable='true']")
    Wait-Node "//node[@text='Watched' and @checked='true']" | Out-Null

    Device shell settings put system font_scale 2.0 | Out-Null
    Launch
    Tap (Wait-Node "//node[@text='Wishlist' and @checkable='true']")
    $segment = Wait-Node "//node[@text='Wishlist' and @checked='true']"
    $densityOutput = (Device shell wm density) -join " "
    $densities = [regex]::Matches($densityOutput, '\d+')
    $density = [double]$densities[$densities.Count - 1].Value / 160
    $rect = Bounds $segment
    if (($rect[3] - $rect[1]) / $density -lt 48) { throw "Segment touch target is smaller than 48dp." }
    $card = Wait-Node "//node[contains(@content-desc,'Shared by ') and @clickable='true']"
    if ($card.'content-desc' -match '…') { throw "Accessible member names were truncated." }
    foreach ($member in @("Sam", "Priya", "Jordan")) {
        if (-not $card.'content-desc'.Contains($member)) { throw "Large-text attribution is missing $member." }
    }
    foreach ($viewer in @("You", "Sam", "Priya")) {
        if (-not $card.'content-desc'.Contains($viewer)) { throw "Large-text viewing attribution is missing $viewer." }
    }
    $cards = (Tree).SelectNodes("//node[contains(@content-desc,'Shared by ') and @clickable='true']")
    $lefts = @($cards | ForEach-Object { (Bounds $_)[0] } | Select-Object -Unique)
    if ($lefts.Count -ne 1) { throw "Large-text wishlist must remain a single column." }
    Write-Output "PASS: native segments, private save, named sharing/removal, movie navigation, shared/viewed attribution and 200% font scaling."
}
finally {
    if ($originalScale -eq "null") {
        Device shell settings delete system font_scale | Out-Null
    }
    else {
        Device shell settings put system font_scale $originalScale | Out-Null
    }
    Device shell rm -f /sdcard/theaterlog-wishlist-test.xml | Out-Null
}

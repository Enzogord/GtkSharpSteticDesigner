# Builds the archive of a release from the last commit: .\make-release.ps1
# The result is in the folder artifacts, uncommitted changes do not get into it
$ErrorActionPreference = 'Stop'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('stetic-release-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $temp 'source'
try {
	git clone --quiet $PSScriptRoot $source
	if($LASTEXITCODE -ne 0) { throw 'The repository is not cloned' }
	dotnet build (Join-Path $source 'GtkSharpSteticDesigner.sln') -c Release -v quiet -nologo
	if($LASTEXITCODE -ne 0) { throw 'The build has failed' }
	$app = Join-Path $source 'src\GtkSharpSteticDesigner.App\bin\Release\net48'
	$version = (Get-Item (Join-Path $app 'GtkSharpSteticDesigner.exe')).VersionInfo.ProductVersion
	$name = "GtkSharpSteticDesigner-$version"
	$folder = Join-Path $temp $name
	Copy-Item $app $folder -Recurse
	Copy-Item (Join-Path $source 'src\GtkSharpSteticDesigner.Cli\bin\Release\net48') (Join-Path $folder 'cli') -Recurse
	$artifacts = Join-Path $PSScriptRoot 'artifacts'
	New-Item -ItemType Directory -Force $artifacts | Out-Null
	$archive = Join-Path $artifacts "$name.zip"
	if(Test-Path $archive) { Remove-Item $archive }
	Compress-Archive $folder $archive
	"$archive`nSHA-256: $((Get-FileHash $archive -Algorithm SHA256).Hash)"
} finally {
	if(Test-Path $temp) { Remove-Item $temp -Recurse -Force }
}

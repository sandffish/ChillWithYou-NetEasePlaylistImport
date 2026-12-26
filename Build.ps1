$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
[xml]$project = Get-Content NetEasePlaylistImport.csproj -Raw
$managed = '../Chill With You_Data/Managed'
$paths = foreach ($ref in $project.Project.ItemGroup.Reference) {
    $ref.HintPath.Replace('$(GameManagedDir)', $managed).Replace('$(BepInExDir)', '../BepInEx/core')
}
$paths += 'mscorlib','System','System.Core','System.Net.Http','netstandard','System.Xml','System.Runtime.Serialization','System.Numerics' | ForEach-Object { "$managed/$_.dll" }
$refs = foreach ($file in $paths) { [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Resolve-Path $file).Path) }
$trees = foreach ($file in Get-ChildItem src -Recurse -Filter *.cs) {
    [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName), $null, $file.Name)
}
$trees += [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText('[assembly:System.Reflection.AssemblyVersion("' + $project.Project.PropertyGroup.Version + '.0")]')
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$comp = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('NetEasePlaylistImport',[Microsoft.CodeAnalysis.SyntaxTree[]]$trees,[Microsoft.CodeAnalysis.MetadataReference[]]$refs,$options)
$null = New-Item bin/Release -ItemType Directory -Force
$stream = [IO.File]::Create((Join-Path $PSScriptRoot 'bin/Release/NetEasePlaylistImport.dll'))
try { $result = $comp.Emit($stream) } finally { $stream.Dispose() }
$result.Diagnostics | Where-Object Severity -ne Hidden | Sort-Object -Unique -Property { $_.ToString() } | ForEach-Object { $_.ToString() }
if (!$result.Success) { throw 'Build failed' }


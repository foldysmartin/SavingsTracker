namespace SavingsTracker.ArchitectureTests

open System.IO
open System.Xml.Linq
open global.Xunit

module internal Paths =
    let directoryOf (path: string) =
        match Path.GetDirectoryName path with
        | null -> failwithf "Could not resolve the directory of %s" path
        | directory -> directory

    let changeExtension (extension: string) (path: string) =
        match Path.ChangeExtension(path, extension) with
        | null -> failwithf "Could not apply the %s extension to %s" extension path
        | changed -> changed

    let fileNameWithoutExtension (path: string) =
        match Path.GetFileNameWithoutExtension path with
        | null -> failwithf "Could not resolve the file name of %s" path
        | name -> name

module internal Repository =
    let rec private findRoot (directory: DirectoryInfo) =
        if File.Exists(Path.Combine(directory.FullName, "SavingsTracker.slnx")) then
            directory.FullName
        else
            match directory.Parent with
            | null -> failwithf "Could not locate SavingsTracker.slnx above %s" directory.FullName
            | parent -> findRoot parent

    /// The test assembly runs from <repo>/tests/<project>/bin/<config>/<tfm>, so walking
    /// up from the base directory always reaches the repository root regardless of cwd.
    let root = findRoot (DirectoryInfo System.AppContext.BaseDirectory)

type internal FSharpProject =
    {
        Path: string
        Name: string
        OutputType: string
        CompileItems: string list
        ResourceItems: string list
    }

module internal Discovery =
    let private loadProject (projectPath: string) =
        let document = XDocument.Load projectPath
        let outputType =
            document.Descendants(XName.Get "OutputType")
            |> Seq.tryHead
            |> Option.map (fun element -> element.Value.Trim())
            |> Option.defaultValue "Library"
        let projectDirectory = Paths.directoryOf projectPath
        let includes (elementName: string) =
            document.Descendants(XName.Get elementName)
            |> Seq.choose (fun element ->
                match element.Attribute(XName.Get "Include") with
                | null -> None
                | attribute -> Some(Path.GetFullPath(Path.Combine(projectDirectory, attribute.Value))))
            |> List.ofSeq
        {
            Path = projectPath
            Name = Paths.fileNameWithoutExtension projectPath
            OutputType = outputType
            CompileItems = includes "Compile"
            ResourceItems = includes "EmbeddedResource"
        }

    let libraryProjects () =
        let sourceDirectory = Path.Combine(Repository.root, "src")
        let projectPaths =
            Directory.EnumerateDirectories sourceDirectory
            |> Seq.collect (fun directory -> Directory.EnumerateFiles(directory, "*.fsproj"))
            |> List.ofSeq
        let duplicateDirectory =
            projectPaths
            |> List.groupBy Paths.directoryOf
            |> List.tryFind (fun (_, paths) -> List.length paths > 1)
        match duplicateDirectory with
        | Some (directory, paths) ->
            failwithf "Expected at most one .fsproj in %A but found %A" directory paths
        | None -> ()
        projectPaths
        |> List.map loadProject
        |> List.filter (fun project -> project.OutputType <> "Exe" && project.OutputType <> "WinExe")

module private SignatureLayout =
    let private isSignature (path: string) = path.EndsWith ".fsi"

    let private implementationFor (path: string) = Paths.changeExtension ".fs" path

    let pairingFailures () =
        [ for project in Discovery.libraryProjects () do
              let items = project.CompileItems |> List.indexed
              for (index, signature) in items do
                  if isSignature signature then
                      let expected = implementationFor signature
                      match project.CompileItems |> List.tryItem (index + 1) with
                      | Some actual when actual = expected -> ()
                      | Some actual ->
                          yield
                              sprintf
                                  "%s: %s must compile immediately before %s, but is followed by %s"
                                  project.Path
                                  signature
                                  expected
                                  actual
                      | None ->
                          yield
                              sprintf
                                  "%s: %s has no implementation compiled after it (expected %s)"
                                  project.Path
                                  signature
                                  expected ]

    let private declaresInternal (line: string) =
        line.StartsWith "module internal " || line.StartsWith "type internal "

    let private hasPublicDeclaration (path: string) =
        File.ReadAllText path
        |> fun text -> text.Split '\n'
        |> Array.map (fun line -> line.Trim())
        |> Array.exists (fun line ->
            (line.StartsWith "module " || line.StartsWith "type " || line.StartsWith "let ")
            && not (declaresInternal line))

    let unpairedFailures () =
        [ for project in Discovery.libraryProjects () do
              let implementationsWithSignatures =
                  project.CompileItems
                  |> List.filter isSignature
                  |> List.map implementationFor
                  |> Set.ofList
              for item in project.CompileItems do
                  if not (isSignature item) && not (Set.contains item implementationsWithSignatures) then
                      if hasPublicDeclaration item then
                          yield
                              sprintf
                                  "%s: %s has no signature file and is not internal. Add %s or mark the module/type internal."
                                  project.Path
                                  item
                                  (Paths.changeExtension ".fsi" item) ]

    let autoOpenFailures () =
        [ for project in Discovery.libraryProjects () do
              for item in project.CompileItems do
                  if File.ReadAllText(item).Contains "[<AutoOpen>]" then
                      yield
                          sprintf
                              "%s: %s declares [<AutoOpen>]; public modules must be opened explicitly."
                              project.Path
                              item ]

module SignatureLayoutTests =
    [<Fact>]
    let ``signature files compile immediately before their implementation`` () =
        let failures = SignatureLayout.pairingFailures ()
        Assert.True(List.isEmpty failures, String.concat "\n" failures)

    [<Fact>]
    let ``unpaired compiled files are internal`` () =
        let failures = SignatureLayout.unpairedFailures ()
        Assert.True(List.isEmpty failures, String.concat "\n" failures)

    [<Fact>]
    let ``no source library uses AutoOpen`` () =
        let failures = SignatureLayout.autoOpenFailures ()
        Assert.True(List.isEmpty failures, String.concat "\n" failures)

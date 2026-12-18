"""Project language choices must describe saved content, not the output catalog."""
import json
import sys
from pathlib import Path
import subprocess
import tempfile
import unittest
from tests.test_contextual_menus import MAC, WIN

CASES = [
 ('en','summary','saved',{'summary':'Hello'},True),
 ('fr','summary','saved',{'summary':'  \n '},False),
 ('de','transcript','saved',{'transcript':[]},False),
 ('hi','transcript','saved',{'transcript':[{'id':'a','start':0,'end':1,'text':'Hello'}]},True),
 ('auto','descriptions','saved',{'cues':[{'id':'b','start':1,'end':2,'text':'Description'}]},True),
 ('mr','descriptions','saved',{'importedADTranscript':{'mode':'combined','segments':[{'id':'c','start':2,'end':3,'text':'Imported'}]}},True),
 ('es','adAudio','saved',{'importedAudioDescription':{'mode':'narration','sourceName':'one.wav','path':'audio/one.wav'}},True),
 ('it','adAudio','saved',{'importedAudioDescription':{'mode':'narration','sourceName':'one.wav','path':''}},False),
 ('ja','summary','draft',{'summary':'Waiting for review'},False),
 ('ko','summary','discarded',{'summary':'Removed'},False),
 ('','summary','saved',{'summary':'No language'},False),
 ('zz-custom','summary','saved',{'summary':'Older project language'},True),
 ('hi','summary','saved',{'summary':'Second saved version'},True),
]

class LibraryLanguageFilters(unittest.TestCase):
    @unittest.skipUnless(sys.platform == 'darwin', 'Requires the macOS Swift and AppKit toolchain')
    def test_mac_production_saved_content_and_choices(self):
        harness='''import Foundation
@main struct Main { static func main() {
func library(savedLanguageResults: [SavedLanguageResult], integrityPlaceholder: Bool = false) -> StudioProject {
    let json = #"{"schemaVersion":2,"id":"p","name":"Legacy","source":"video.mp4","duration":10,"width":192,"height":108,"hasAudio":true,"createdAt":0,"updatedAt":0,"thumbnails":[],"transcript":[],"summary":"","cues":[],"exports":[],"status":"ready"}"#
    var project = try! JSONDecoder().decode(StudioProject.self, from: Data(json.utf8))
    project.languageResults = savedLanguageResults
    project.integrityPlaceholder = integrityPlaceholder
    return project
}
var rows=[SavedLanguageResult]()
'''
        for language,kind,state,payload,expected in CASES:
            data=json.dumps(payload,ensure_ascii=False)
            harness+='do { let payload=try! JSONDecoder().decode(SavedLanguagePayload.self,from:Data('+json.dumps(data)+'.utf8)); let row=SavedLanguageResult(id:UUID().uuidString,kind:'+json.dumps(kind)+',language:'+json.dumps(language)+',version:1,createdAt:0,updatedAt:0,origin:"test",state:'+json.dumps(state)+',payload:payload);let project=library(savedLanguageResults:[row]);precondition(project.matchesLanguage('+json.dumps(language)+') == '+str(expected).lower()+');precondition(project.matchesLanguage("all")); rows.append(row) }\n'
        expected=sorted(set(case[0] for case in CASES if case[4]))
        harness+='let project=library(savedLanguageResults:rows);let options=OutputLanguage.projectFilterOptions([project,project]);precondition(Set(options.map(\\.id)) == Set('+json.dumps(expected)+'));precondition(options.count == '+str(len(expected))+');precondition(OutputLanguage.projectFilterOptions([]).isEmpty);precondition(!project.matchesLanguage("ar"));precondition(library(savedLanguageResults:[]).matchesLanguage("all"));\n'
        harness+='''
var gemini = rows[0]
gemini.aiProcessing = ["text": SavedAIProcessing(provider:"gemini-developer", source:"recorded")]
var vertex = rows[4]
vertex.aiProcessing = ["text": SavedAIProcessing(provider:"vidi", source:"assigned")]
var expressDraft = gemini
expressDraft.state = "draft"
expressDraft.aiProcessing = ["text": SavedAIProcessing(provider:"vertex-express", source:"recorded")]
var legacy = rows[0]
legacy.origin = "ai"
legacy.aiProcessing = ["text": SavedAIProcessing(provider:"vertex-ai", source:"recorded")]
var independent = legacy
independent.aiProcessing = ["text": SavedAIProcessing(provider:"openai", source:"recorded")]
precondition(library(savedLanguageResults:[rows[0]]).matchesAIProvider("gemini-developer"))
precondition(legacy.versionFact("text")?.title.contains("Vertex") == true)
let mixed = library(savedLanguageResults:[gemini,vertex,expressDraft,legacy,independent])
for filter in ["all","gemini-developer","openai","vidi"] { precondition(mixed.matchesAIProvider(filter)) }
for filter in ["vertex-ai","vertex-express","none","unknown"] { precondition(!mixed.matchesAIProvider(filter)) }
let unprocessed = library(savedLanguageResults:[])
precondition(SavedAIProvider.projectFilterOptions([]) == ["all"])
precondition(SavedAIProvider.projectFilterOptions([mixed,unprocessed,mixed]) ==
    ["all","gemini-developer","openai","vidi","none"])
precondition(SavedAIProvider.projectFilterOptions([unprocessed]) == ["all","none"])
var manual = vertex
manual.aiProcessing = ["narration": SavedAIProcessing(provider:"vertex-ai", source:"recorded")]
manual.origin = "imported_modified"
precondition(library(savedLanguageResults:[manual,expressDraft]).matchesAIProvider("none"))
precondition(!library(savedLanguageResults:[manual]).matchesAIProvider("vertex-ai"))
legacy.aiProcessing = ["text": SavedAIProcessing(provider:"none", source:"assigned")]
precondition(library(savedLanguageResults:[legacy]).matchesAIProvider("none"))
precondition(library(savedLanguageResults:[],integrityPlaceholder:true).matchesAIProvider("unknown"))
print("PASS: Swift saved-language and AI provider matching, legacy status, and analysis-only attribution")
} }
'''
        self.compile_swift(harness)

    def compile_swift(self,harness):
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder);(path/'Main.swift').write_text(harness)
            sys.path.insert(0, str(MAC/'script'))
            from native_tests import run
            run(path/'Main.swift')

    def test_windows_production_saved_content_and_choices(self):
        harness='''using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;
using Vidi_Studio_Windows.Models;
class MainProgram {static void Main() {var rows=new List<LanguageResult>();
'''
        for language,kind,state,payload,expected in CASES:
            harness+='{var row=new LanguageResult {Language='+json.dumps(language)+',Kind='+json.dumps(kind)+',State='+json.dumps(state)+',Payload=JsonDocument.Parse('+json.dumps(json.dumps(payload))+').RootElement};var project=new StudioProject {LanguageResults=new(){row}};if(project.MatchesLanguage('+json.dumps(language)+') != '+str(expected).lower()+')throw new Exception("Wrong saved-content match");rows.Add(row);}\n'
        expected=sorted(set(case[0] for case in CASES if case[4]))
        harness+='var all=new StudioProject {LanguageResults=rows};var options=OutputLanguage.ProjectFilterOptions(new[]{all,all});if(!options.Select(o=>o.Id).OrderBy(id=>id,StringComparer.Ordinal).SequenceEqual(new[]{'+','.join(json.dumps(c) for c in expected)+'}))throw new Exception("Wrong options");if(OutputLanguage.ProjectFilterOptions(Array.Empty<StudioProject>()).Count!=0 || !new StudioProject().MatchesLanguage("all") || all.MatchesLanguage("ar"))throw new Exception("Empty/unknown match");\n'
        harness+='''
var gemini = rows[0];
gemini.AIProcessing = new() {["text"]=new(){Provider="gemini-developer",Source="recorded"}};
var vertex = rows[4];
vertex.AIProcessing = new() {["text"]=new(){Provider="vidi",Source="assigned"}};
var express = rows[8];
express.AIProcessing = new() {["text"]=new(){Provider="vertex-express",Source="recorded"}};
var legacy = rows[11];
legacy.Origin = "ai";
legacy.AIProcessing = new() {["text"]=new(){Provider="vertex-ai",Source="recorded"}};
var independent = new LanguageResult { Kind="summary", Payload=legacy.Payload,
    AIProcessing = new() {["text"]=new(){Provider="openai",Source="recorded"}} };
if (!new StudioProject { LanguageResults = new(){rows[3]} }.MatchesAIProvider("gemini-developer"))
    throw new Exception("Earlier analysis must remain Gemini");
if (legacy.VersionFact("text")?.Title.Contains("Vertex") != true) throw new Exception("Historical model origin was lost");
var mixed = new StudioProject {LanguageResults=new(){gemini,vertex,express,legacy,independent}};
foreach (var filter in new[]{"all","gemini-developer","openai","vidi"})
    if (!mixed.MatchesAIProvider(filter)) throw new Exception("Missing provider " + filter);
foreach (var filter in new[]{"vertex-ai","vertex-express","none","unknown"})
    if (mixed.MatchesAIProvider(filter)) throw new Exception("Incorrect provider " + filter);
var unprocessed = new StudioProject();
if (!SavedAIProcessing.ProjectFilterOptions(Array.Empty<StudioProject>()).SequenceEqual(new[]{"all"}) ||
    !SavedAIProcessing.ProjectFilterOptions(new[]{mixed,unprocessed,mixed}).SequenceEqual(
        new[]{"all","gemini-developer","openai","vidi","none"}) ||
    !SavedAIProcessing.ProjectFilterOptions(new[]{unprocessed}).SequenceEqual(new[]{"all","none"}))
    throw new Exception("Provider choices must follow the loaded projects");
vertex.AIProcessing = new() {["narration"]=new(){Provider="vertex-ai",Source="recorded"}};
vertex.Origin = "manual";
if (!new StudioProject{LanguageResults=new(){vertex,express}}.MatchesAIProvider("none"))
    throw new Exception("Narration and pending drafts are outside analysis");
legacy.AIProcessing = new() {["text"]=new(){Provider="none",Source="assigned"}};
if (!new StudioProject{LanguageResults=new(){legacy}}.MatchesAIProvider("none"))
    throw new Exception("An assigned No AI processing result still matched legacy analysis");
if (!new StudioProject{IntegrityPlaceholder=true}.MatchesAIProvider("unknown"))
    throw new Exception("Unavailable attribution must be unknown");
Console.WriteLine("PASS: C# saved-language and AI provider matching, legacy status, and analysis-only attribution");
} }
'''
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder);(path/'Program.cs').write_text(harness)
            sys.path.insert(0, str(WIN/'script'))
            from portable_models import stage
            stage(path)
            (path/'Check.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(path/'Check.csproj')],capture_output=True,text=True)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)

    def test_choices_and_matches_share_unfiltered_content_source(self):
        page=(MAC/'VidiStudio/ProjectBrowserPage.swift').read_text()
        menu=(MAC/'VidiStudio/KeyboardShortcuts.swift').read_text()
        self.assertIn('OutputLanguage.projectFilterOptions(projects)',page)
        self.assertIn('sort: projectSort, languageOptions: languageOptions',page)
        self.assertIn('}, languageOptions: languageOptions',page)
        self.assertIn('ForEach(allProjects.languageOptions)',menu)
        self.assertIn('!options.contains(where: { $0.id == languageFilter })',page)
        model=(WIN/'Vidi Studio Windows/ViewModels/StudioViewModel.cs').read_text()
        self.assertLess(model.index('OutputLanguage.ProjectFilterOptions(loaded)'),model.index('var desired = loaded.Where'))
        self.assertIn('LanguageFilter = "all";',model)
        windows=(WIN/'Vidi Studio Windows/MainWindow.Menus.cs').read_text()
        self.assertIn('Concat(Model.ProjectFilterLanguages)',windows)
        self.assertIn('string.Join("|", Model.ProjectFilterLanguages.Select',windows)
        ui=(WIN/'Vidi Studio Windows/MainWindow.LanguageResults.cs').read_text()
        self.assertIn('updatingLanguageFilters',ui)
        self.assertIn('!current.SequenceEqual(options)',ui)
        self.assertNotIn('Concat(OutputLanguage.Options).ToList();\n        GalleryLanguageFilter',ui)

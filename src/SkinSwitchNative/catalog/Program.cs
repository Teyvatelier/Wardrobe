try {
    if(args is ["transparency",var tg,var td,var tt,var tc,var to]){MaterialBuild.Run(tg,td,tt,tc,to,transparency:true);return 0;}
    if(args is ["preview-faces",var faceGame,var faceDepths,var faceTargets,var faceCatalog,var faceOutput]){MaterialBuild.Run(faceGame,faceDepths,faceTargets,faceCatalog,faceOutput,true);return 0;}
    if(args is ["scan-npcs",var npcGame,var tables,var refs,var target]){NativeScan.Run(npcGame,tables,target,npcReferences:refs);return 0;}
    if(args is ["audit-materials",var materialGame]){CatalogAudit.Materials(materialGame);return 0;}
    if(args is ["materials",var game,var depths,var targets,var catalog,var output]){MaterialBuild.Run(game,depths,targets,catalog,output);return 0;}
    if(args.Length==4 && args[0]=="scan") {NativeScan.Run(args[1],args[2],args[3]);return 0;}
    if(args.Length==4 && args[0]=="owners") {NativeScan.Run(args[1],args[2],args[3],true);return 0;}
    if(args.Length==3 && args[0]=="references"){SkinSwitchNative.Files.Save(args[2],CatalogBuild.ReadAll(args[1]));return 0;}
    if(args.Length==2 && args[0]=="audit"){CatalogAudit.Run(args[1]);return 0;}
    if(args.Length==6 && args[0]=="build"){CatalogBuild.Build(args[1],args[2],args[3],args[4],args[5]);return 0;}
    throw new ArgumentException("scan GAME EXCEL_DIR WORK_DIR\nreferences PLAYER_CHARACTER_DATA OUTPUT_JSON\nbuild REFERENCES_OR_PLAYER_CHARACTER_DATA OBSERVED_JSONL GAME TARGETS_JSON OUTPUT_JSON\naudit GAME");
}catch(Exception e){Console.Error.WriteLine(e);return 1;}

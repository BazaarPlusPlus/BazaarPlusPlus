#!/usr/bin/env python3
"""Generate the standalone host project using only Python's standard library."""
import hashlib
import json
import subprocess
from pathlib import Path
import plistlib
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PRODUCT = 'BazaarPlusPlus'
# Preserve the existing sandbox across updates.
BUNDLE_ID = 'com.bazaarplusplus.ios'


def generate():
    catalog = ROOT / 'build/app-icon/Assets.xcassets'
    icon = catalog / 'AppIcon.appiconset'
    icon.mkdir(parents=True, exist_ok=True)
    subprocess.run(['xcrun', 'swift', str(ROOT / 'tools/export-app-icon.swift'),
                    str(ROOT.parent / 'design/assets/Logos/app-icon.png'),
                    str(icon / 'AppIcon.png')], check=True)
    info = {'author': 'xcode', 'version': 1}
    (catalog / 'Contents.json').write_text(json.dumps({'info': info}) + '\n')
    (icon / 'Contents.json').write_text(json.dumps({
        'images': [{'filename': 'AppIcon.png', 'idiom': 'universal', 'platform': 'ios', 'size': '1024x1024'}],
        'info': info}, indent=2) + '\n')
    objects = {}

    def add(identity, isa, **fields):
        key = hashlib.sha1(('bpp-ios:' + identity).encode()).hexdigest()[:24].upper()
        objects[key] = dict(isa=isa, **fields)
        return key

    def file(path, kind, tree='SOURCE_ROOT'):
        return add('file:' + path, 'PBXFileReference', path=path,
                   lastKnownFileType=kind, sourceTree=tree)

    source_files = [
        file('Host/main.mm', 'sourcecode.cpp.objcpp'),
        file('Host/GhostPushHost.m', 'sourcecode.c.objc'),
    ]
    source_files += [file(p.relative_to(ROOT / 'app').as_posix(), 'sourcecode.swift') for p in sorted((ROOT / 'app').glob('*/*.swift'))]
    sources = add('sources', 'PBXSourcesBuildPhase', buildActionMask=2147483647,
                  files=[add('compile:' + f, 'PBXBuildFile', fileRef=f) for f in source_files],
                  runOnlyForDeploymentPostprocessing=0)
    framework = file('UnityFramework.framework', 'wrapper.framework', 'BPP_FRAMEWORK_PRODUCTS')
    embed = add('embed', 'PBXCopyFilesBuildPhase', buildActionMask=2147483647,
                dstPath='', dstSubfolderSpec=10, name='Embed Runtime',
                files=[add('embed-framework', 'PBXBuildFile', fileRef=framework,
                           settings={'ATTRIBUTES': ['CodeSignOnCopy', 'RemoveHeadersOnCopy']})],
                runOnlyForDeploymentPostprocessing=0)
    # main.mm loads the framework with NSBundle, so it is embedded, not linked.
    frameworks = add('frameworks', 'PBXFrameworksBuildPhase', buildActionMask=2147483647,
                     files=[], runOnlyForDeploymentPostprocessing=0)
    # Compile the full-resolution master through the standard iOS icon catalog.
    assets = file('../build/app-icon/Assets.xcassets', 'folder.assetcatalog')
    privacy = file('Resources/PrivacyInfo.xcprivacy', 'text.xml')
    localizations = ['en', 'zh-Hans', 'zh-Hant']
    localized_strings = add(
        'variant:Localizable.strings',
        'PBXVariantGroup',
        name='Localizable.strings',
        children=[
            add(
                f'file:Resources/{lang}.lproj/Localizable.strings',
                'PBXFileReference',
                name=lang,
                path=f'Resources/{lang}.lproj/Localizable.strings',
                lastKnownFileType='text.plist.strings',
                sourceTree='SOURCE_ROOT',
            )
            for lang in localizations
        ],
        sourceTree='<group>',
    )
    resources = add('resources', 'PBXResourcesBuildPhase', buildActionMask=2147483647,
                    files=[add('resource:' + f, 'PBXBuildFile', fileRef=f) for f in [assets, privacy, localized_strings]],
                    runOnlyForDeploymentPostprocessing=0)
    package = add('package', 'PBXShellScriptBuildPhase', buildActionMask=2147483647,
                  name='Package Runtime Resources', files=[], alwaysOutOfDate=1,
                  inputPaths=['$(TARGET_BUILD_DIR)/$(INFOPLIST_PATH)',
                              '$(TARGET_BUILD_DIR)/$(EXECUTABLE_PATH)',
                              '$(TARGET_BUILD_DIR)/$(FRAMEWORKS_FOLDER_PATH)/UnityFramework.framework/UnityFramework'],
                  outputPaths=[], runOnlyForDeploymentPostprocessing=0, shellPath='/bin/sh',
                  shellScript='set -eu\n'
                  '/usr/bin/python3 "$BPP_REPOSITORY_ROOT/tools/package-app.py" '
                  '"$TARGET_BUILD_DIR/$WRAPPER_NAME" "$BPP_RUNTIME_PLATFORM"\n')
    settings = {
        'PRODUCT_NAME': PRODUCT, 'PRODUCT_BUNDLE_IDENTIFIER': BUNDLE_ID,
        'INFOPLIST_FILE': 'Resources/Info.plist', 'CODE_SIGN_STYLE': 'Automatic',
        'ASSETCATALOG_COMPILER_APPICON_NAME': 'AppIcon',
        'SDKROOT': 'iphoneos', 'SUPPORTED_PLATFORMS': 'iphoneos iphonesimulator',
        'TARGETED_DEVICE_FAMILY': '1,2', 'IPHONEOS_DEPLOYMENT_TARGET': '15.0',
        'CLANG_ENABLE_OBJC_ARC': 'YES', 'CLANG_ENABLE_MODULES': 'YES',
        'CLANG_CXX_LANGUAGE_STANDARD': 'c++17', 'SWIFT_VERSION': '5.0',
        'ENABLE_USER_SCRIPT_SANDBOXING': 'NO', 'ENABLE_BITCODE': 'NO',
        'BPP_REPOSITORY_ROOT': '$(SRCROOT)/..',
        'BPP_RUNTIME_PLATFORM[sdk=iphoneos*]': 'device',
        'BPP_RUNTIME_PLATFORM[sdk=iphonesimulator*]': 'simulator',
        'BPP_RUNTIME_ROOT': '$(BPP_REPOSITORY_ROOT)/build/ios/$(BPP_RUNTIME_PLATFORM)',
        'BPP_FRAMEWORK_PRODUCTS': '$(BPP_RUNTIME_ROOT)/derived/Build/Products/Release$(EFFECTIVE_PLATFORM_NAME)',
        'FRAMEWORK_SEARCH_PATHS': ['$(inherited)', '$(BPP_FRAMEWORK_PRODUCTS)'],
        'LD_RUNPATH_SEARCH_PATHS': ['$(inherited)', '@executable_path/Frameworks'],
        'OTHER_LDFLAGS': ['$(inherited)', '-framework', 'UIKit', '-framework', 'Foundation', '-framework', 'CoreGraphics', '-framework', 'UserNotifications'],
        'DEVELOPMENT_TEAM[sdk=iphonesimulator*]': '',
        'CODE_SIGN_IDENTITY[sdk=iphonesimulator*]': '-',
        'CODE_SIGN_STYLE[sdk=iphonesimulator*]': 'Manual',
        # Without the larger memory limit iOS kills the game with signal 9 on entering it.
        'CODE_SIGN_ENTITLEMENTS[sdk=iphoneos*]': 'Resources/device.entitlements',
    }
    configs = []
    configuration = file('App.xcconfig', 'text.xcconfig')
    for name in ['Debug', 'Release']:
        configs.append(add('config:' + name, 'XCBuildConfiguration', name=name,
                           baseConfigurationReference=configuration,
                           buildSettings={**settings, 'SWIFT_OPTIMIZATION_LEVEL': '-Onone' if name == 'Debug' else '-O',
                                          'GCC_OPTIMIZATION_LEVEL': '0' if name == 'Debug' else 's'}))
    config_list = add('configs', 'XCConfigurationList', buildConfigurations=configs,
                      defaultConfigurationIsVisible=0, defaultConfigurationName='Release')
    product = add('product', 'PBXFileReference', explicitFileType='wrapper.application',
                  path=PRODUCT + '.app', sourceTree='BUILT_PRODUCTS_DIR')
    target = add('app', 'PBXNativeTarget', name=PRODUCT, productName=PRODUCT,
                 productType='com.apple.product-type.application', productReference=product,
                 buildConfigurationList=config_list, buildPhases=[sources, frameworks, resources, embed, package],
                 buildRules=[], dependencies=[])
    products = add('products', 'PBXGroup', name='Products', children=[product], sourceTree='<group>')
    group = add('root', 'PBXGroup', children=[*source_files, file('Host/GhostPushHost.h', 'sourcecode.c.h'), file('Resources/Info.plist', 'text.plist.xml'), privacy, localized_strings, assets, configuration, framework, products], sourceTree='<group>')
    project_configs = [add('project:' + name, 'XCBuildConfiguration', name=name, buildSettings={})
                       for name in ['Debug', 'Release']]
    project_list = add('project-configs', 'XCConfigurationList', buildConfigurations=project_configs,
                       defaultConfigurationIsVisible=0, defaultConfigurationName='Release')
    project = add('project', 'PBXProject', buildConfigurationList=project_list,
                  compatibilityVersion='Xcode 14.0', developmentRegion='en', knownRegions=['en', 'Base', *localizations[1:]],
                  mainGroup=group, productRefGroup=products, projectDirPath='', projectRoot='', targets=[target],
                  attributes={'LastUpgradeCheck': '1600'})
    path = ROOT / f'app/{PRODUCT}.xcodeproj'
    path.mkdir(exist_ok=True)
    (path / 'project.pbxproj').write_bytes(plistlib.dumps(dict(archiveVersion='1', classes={}, objectVersion='56', objects=objects, rootObject=project)))
    scheme = ET.Element('Scheme', LastUpgradeVersion='1600', version='1.3')

    def reference(parent):
        ET.SubElement(parent, 'BuildableReference', BuildableIdentifier='primary', BlueprintIdentifier=target,
                      BuildableName=PRODUCT + '.app', BlueprintName=PRODUCT, ReferencedContainer=f'container:{PRODUCT}.xcodeproj')

    build = ET.SubElement(scheme, 'BuildAction', parallelizeBuildables='YES', buildImplicitDependencies='YES')
    entries = ET.SubElement(build, 'BuildActionEntries')
    entry = ET.SubElement(entries, 'BuildActionEntry', **{key: 'YES' for key in ['buildForTesting', 'buildForRunning', 'buildForProfiling', 'buildForArchiving', 'buildForAnalyzing']})
    reference(entry)
    launch = ET.SubElement(scheme, 'LaunchAction', buildConfiguration='Debug',
                           selectedDebuggerIdentifier='Xcode.DebuggerFoundation.Debugger.LLDB',
                           selectedLauncherIdentifier='Xcode.IDEFoundation.Launcher.LLDB', launchStyle='0',
                           useCustomWorkingDirectory='NO', ignoresPersistentStateOnLaunch='NO',
                           debugDocumentVersioning='YES', allowLocationSimulation='YES')
    reference(ET.SubElement(launch, 'BuildableProductRunnable', runnableDebuggingMode='0'))
    ET.SubElement(scheme, 'AnalyzeAction', buildConfiguration='Debug')
    ET.SubElement(scheme, 'ArchiveAction', buildConfiguration='Release', revealArchiveInOrganizer='YES')
    shared = path / 'xcshareddata/xcschemes'
    shared.mkdir(parents=True, exist_ok=True)
    ET.indent(scheme)
    ET.ElementTree(scheme).write(shared / f'{PRODUCT}.xcscheme', encoding='utf-8', xml_declaration=True)
    return path


if __name__ == '__main__':
    print(generate())

// Round trip for ThIDE's Mapiah compatibility check (tools/mapiah-compat in the ThIDE repository).
//
// Copied into the test/ folder of a temporary Mapiah checkout for one run; it is not part of Mapiah.
// For every .th2 file under THIDE_RT_IN it does what Mapiah does on open and Save: reads the file with
// TH2FileParser and writes it back with TH2FileWriter (the writer options Save uses) under THIDE_RT_OUT,
// at the same relative path. THIDE_RT_RESULT gets one line per file: whether Mapiah read it, and how
// many parse errors it reported. Nothing from the files' contents is written there.
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:mapiah/src/auxiliary/mp_locator.dart';
import 'package:mapiah/src/mp_file_read_write/th2_file_parser.dart';
import 'package:mapiah/src/mp_file_read_write/th2_file_writer.dart';
import 'package:path_provider_platform_interface/path_provider_platform_interface.dart';
import 'package:shared_preferences/shared_preferences.dart';

class _FakePathProviderPlatform extends PathProviderPlatform {
  _FakePathProviderPlatform(this.dir);

  final String dir;

  @override
  Future<String?> getApplicationDocumentsPath() async => dir;

  @override
  Future<String?> getApplicationSupportPath() async => dir;

  @override
  Future<String?> getTemporaryPath() async => dir;
}

void main() {
  final String inDir = Platform.environment['THIDE_RT_IN'] ?? '';
  final String outDir = Platform.environment['THIDE_RT_OUT'] ?? '';
  final String resultPath = Platform.environment['THIDE_RT_RESULT'] ?? '';

  TestWidgetsFlutterBinding.ensureInitialized();
  SharedPreferences.setMockInitialValues(<String, Object>{});
  PathProviderPlatform.instance = _FakePathProviderPlatform(
    Directory.systemTemp.path,
  );

  test('ThIDE compatibility round trip', () async {
    expect(inDir, isNotEmpty, reason: 'THIDE_RT_IN is not set');
    expect(outDir, isNotEmpty, reason: 'THIDE_RT_OUT is not set');
    expect(resultPath, isNotEmpty, reason: 'THIDE_RT_RESULT is not set');

    final MPLocator mpLocator = MPLocator();
    final List<File> inputs =
        Directory(inDir)
            .listSync(recursive: true)
            .whereType<File>()
            .where((File f) => f.path.toLowerCase().endsWith('.th2'))
            .toList()
          ..sort((File a, File b) => a.path.compareTo(b.path));
    final StringBuffer results = StringBuffer();
    int ok = 0;
    int fail = 0;

    for (final File input in inputs) {
      final String rel = input.path
          .substring(inDir.length)
          .replaceAll('\\', '/')
          .replaceFirst(RegExp(r'^/+'), '');
      Map<String, Object> record;

      try {
        mpLocator.mpGeneralController.reset();
        final (th2File, bool isSuccessful, List<String> errors) =
            await TH2FileParser().parse(
              input.path,
              fileBytes: input.readAsBytesSync(),
            );

        if (isSuccessful) {
          final File output = File('$outDir/$rel');

          output.parent.createSync(recursive: true);
          output.writeAsBytesSync(
            TH2FileWriter().toBytes(
              th2File,
              includeEmptyLines: true,
              useOriginalRepresentation: true,
            ),
          );
          ok++;
          record = <String, Object>{'file': rel, 'ok': true, 'errors': 0};
        } else {
          fail++;
          record = <String, Object>{
            'file': rel,
            'ok': false,
            'errors': errors.length,
          };
        }
      } catch (e) {
        fail++;
        record = <String, Object>{
          'file': rel,
          'ok': false,
          'errors': -1,
          'exception': e.runtimeType.toString(),
        };
      }
      results.writeln(jsonEncode(record));
    }

    File(resultPath).writeAsStringSync(results.toString());
    // ignore: avoid_print
    print('THIDE_RT ok=$ok fail=$fail');
  }, timeout: Timeout.none);
}

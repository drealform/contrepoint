import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import {
    collapseFolderCounts,
    collapseLargeFolders,
    countFilesByFolder,
    extensionOf,
    isInCollapsedFolder,
    isUiMarkup,
    isUtf16,
    looksBinary,
    kindByExtension,
    markupFormatOf
} from '../core/outline/fileKinds';

describe('file kinds: the outline\'s one table', () => {
    it('names code, markup and listed files by extension, whatever the case', () => {
        for (const file of ['A.cs', 'b.TSX', 'c.kt', 'd.swift', 'e.gd', 'f.razor', 'g.vue', 'h.hpp', 'i.lua', 'j.dart', 'k.mm']) {
            assert.equal(kindByExtension(`src/${file}`), 'code', file);
        }
        for (const file of ['Main.axaml', 'Main.xaml', 'View.xib', 'Main.storyboard', 'Login.fxml', 'Dialog.ui', 'Level.tscn']) {
            assert.equal(kindByExtension(file), 'markup', file);
        }
        for (const file of ['appsettings.json', 'README.md', 'App.csproj', '.gitignore', 'Makefile', 'notes.txt']) {
            assert.equal(kindByExtension(file), 'listed', file);
        }
    });

    it('reads the extension of the file name, never of a folder', () => {
        assert.equal(extensionOf('C:\\repo\\my.folder\\Makefile'), '');
        assert.equal(extensionOf('src/.editorconfig'), '');
        assert.equal(extensionOf('src/App.AXAML'), '.axaml');
    });

    it('outlines an .axaml file with the XAML skeleton', () => {
        assert.equal(markupFormatOf('Views/MainWindow.axaml'), 'xaml');
        assert.equal(markupFormatOf('Scenes/Level.tscn'), 'tscn');
        assert.equal(markupFormatOf('src/App.cs', '<Window x:Class="A"/>'), undefined, 'code is never sniffed');
    });

    it('takes XML whose root element is UI markup as markup, whatever its extension', () => {
        const wpf = '\uFEFF<?xml version="1.0" encoding="utf-8"?>\n<!-- a view -->\n<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">\n</UserControl>';
        const avalonia = '<Window xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">';
        const maui = '<ContentPage xmlns="http://schemas.microsoft.com/dotnet/2021/maui">';
        const codeBehind = '<Page\n    x:Class="App.MainPage"\n    xmlns:x="http://example.org/x">';
        const javafx = '<?xml version="1.0"?>\n<?import javafx.scene.layout.*?>\n<VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1">';
        const qt = '<?xml version="1.0" encoding="UTF-8"?>\n<ui version="4.0">\n <class>Dialog</class>';
        for (const text of [wpf, avalonia, maui, codeBehind, javafx, qt]) {
            assert.equal(isUiMarkup(text), true, text);
            assert.equal(markupFormatOf('Views/Page.xml', text), 'xaml');
        }
    });

    it('leaves plain XML data listed', () => {
        const project = '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup/>\n</Project>';
        const svg = '<svg xmlns="http://www.w3.org/2000/svg" width="16"></svg>';
        const resx = '<?xml version="1.0" encoding="utf-8"?>\n<root>\n  <data name="Title"><value>Hi</value></data>\n</root>';
        const config = '<configuration><appSettings/></configuration>';
        const mention = '<root><!-- xmlns="https://github.com/avaloniaui" --></root>';
        for (const text of [project, svg, resx, config, mention, '{ "a": 1 }', '']) {
            assert.equal(isUiMarkup(text), false, text);
            assert.equal(markupFormatOf('data/file.xml', text), undefined);
        }
    });

    it('collapses a folder with more listed files than the limit, and counts them per extension', () => {
        const files = [
            ...Array.from({ length: 6 }, (_, i) => `Resources/Images/img${i}.png`),
            'Resources/Images/logo.svg',
            'Resources/Strings.resx',
            'README.md'
        ];

        const folders = collapseLargeFolders(files, 5);

        assert.deepEqual(folders, [{
            folder: 'Resources/Images',
            fileCount: 7,
            extensions: [{ extension: '.png', count: 6 }, { extension: '.svg', count: 1 }]
        }]);
        assert.equal(isInCollapsedFolder('Resources/Images/img1.png', new Set(['Resources/Images'])), true);
        assert.equal(isInCollapsedFolder('Resources/Strings.resx', new Set(['Resources/Images'])), false);
        assert.equal(isInCollapsedFolder('Resources/ImagesOld/a.png', new Set(['Resources/Images'])), false);
    });

    it('collapses the largest subfolders first, so the files next to them stay listed', () => {
        const files = [
            ...Array.from({ length: 3 }, (_, i) => `data/a/${i}.json`),
            ...Array.from({ length: 2 }, (_, i) => `data/b/${i}.json`),
            'data/index.json',
            'data/c/0.json'
        ];

        // data holds 7 > 4: its largest subfolder (a, 3 files) goes first, which leaves 4.
        assert.deepEqual(collapseLargeFolders(files, 4).map(f => f.folder), ['data/a']);
    });

    it('collapses a folder whose own files are over the limit, its collapsed subfolders included in its one line', () => {
        const files = [
            ...Array.from({ length: 4 }, (_, i) => `assets/${i}.png`),
            ...Array.from({ length: 4 }, (_, i) => `assets/icons/${i}.png`),
            'notes.txt'
        ];

        const folders = collapseLargeFolders(files, 3);

        assert.deepEqual(folders.map(f => [f.folder, f.fileCount]), [['assets', 8]]);
    });

    it('collapses the workspace folder itself (folder \'\') when its own files are over the limit', () => {
        const files = ['a.md', 'b.md', 'c.txt', 'LICENSE'];

        const folders = collapseLargeFolders(files, 3);

        assert.deepEqual(folders, [{
            folder: '',
            fileCount: 4,
            extensions: [{ extension: '.md', count: 2 }, { extension: '', count: 1 }, { extension: '.txt', count: 1 }]
        }]);
        assert.equal(isInCollapsedFolder('a.md', new Set([''])), true);
    });

    it('counts binary files in a collapsed line but never toward the limit', () => {
        const docs = Array.from({ length: 3 }, (_, i) => `docs/${i}.md`);
        const images = Array.from({ length: 3 }, (_, i) => `img/${i}.png`);

        // 3 listed + 3 binary under a limit of 4: nothing to collapse (the images are never listed anyway).
        assert.deepEqual(collapseLargeFolders(docs, 4, images), []);

        // A folder over the limit counts its binary files in its line.
        const folders = collapseLargeFolders([...docs, 'docs/sub/a.md', 'docs/sub/b.md'], 2, ['docs/logo.png']);
        assert.deepEqual(folders, [{
            folder: 'docs',
            fileCount: 6,
            extensions: [{ extension: '.md', count: 5 }, { extension: '.png', count: 1 }]
        }]);
    });

    it('collapses files counted per folder as it collapses their paths', () => {
        const listed = ['a/1.json', 'a/2.json', 'a/b/3.json', 'c.md'];
        const binary = ['a/b/x.png'];

        const counts = countFilesByFolder(listed, binary);

        assert.deepEqual(collapseFolderCounts(counts, 2), collapseLargeFolders(listed, 2, binary));
        assert.deepEqual(counts.find(c => c.folder === 'a/b'), { folder: 'a/b', listed: { '.json': 1 }, binary: { '.png': 1 } });
    });

    it('looks a path up by its folders, never inside a folder name', () => {
        const folders = new Set(['Assets/Images', 'data']);
        assert.equal(isInCollapsedFolder('Assets/Images/a/b.png', folders), true);
        assert.equal(isInCollapsedFolder('data/x.json', folders), true);
        assert.equal(isInCollapsedFolder('database/x.json', folders), false);
        assert.equal(isInCollapsedFolder('Assets/x.json', folders), false);
        assert.equal(isInCollapsedFolder('anything', new Set()), false);
    });

    it('names binary files by extension and reads UTF-16 text as text', () => {
        assert.equal(kindByExtension('img/logo.PNG'), 'binary');
        assert.equal(kindByExtension('lib/native.dll'), 'binary');
        assert.equal(markupFormatOf('img/logo.png', '<Window x:Class="A"/>'), undefined, 'a binary file is never sniffed');

        const utf16 = new Uint8Array([0xff, 0xfe, 0x3c, 0x00, 0x61, 0x00]);
        assert.equal(isUtf16(utf16), true);
        assert.equal(looksBinary(utf16), false);
        assert.equal(looksBinary(new Uint8Array([0x89, 0x50, 0x00, 0x47])), true);
        assert.equal(looksBinary(new TextEncoder().encode('plain text')), false);
    });

    it('collapses nothing under the limit', () => {
        assert.deepEqual(collapseLargeFolders(['a/b.json', 'a/c.json', 'd.md']), []);
    });
});

import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

function createReactHarness() {
  let cursor = 0
  let hooks = []
  let pendingEffects = []
  let pendingLayoutEffects = []

  function depsChanged(prev, next) {
    if (!prev || !next) return true
    if (prev.length !== next.length) return true
    for (let i = 0; i < prev.length; i += 1) {
      if (!Object.is(prev[i], next[i])) return true
    }
    return false
  }

  const react = {
    useRef(initial) {
      const idx = cursor++
      if (!(idx in hooks)) hooks[idx] = { kind: 'ref', ref: { current: initial } }
      return hooks[idx].ref
    },
    useEffect(fn, deps) {
      const idx = cursor++
      const prev = hooks[idx]
      if (!prev || depsChanged(prev.deps, deps)) {
        pendingEffects.push({ idx, fn, deps })
      }
    },
    useLayoutEffect(fn, deps) {
      const idx = cursor++
      const prev = hooks[idx]
      if (!prev || depsChanged(prev.deps, deps)) {
        pendingLayoutEffects.push({ idx, fn, deps })
      }
    },
  }

  function flush(queue) {
    for (const item of queue) {
      hooks[item.idx]?.cleanup?.()
      const cleanup = item.fn()
      hooks[item.idx] = { kind: 'effect', deps: item.deps, cleanup: typeof cleanup === 'function' ? cleanup : undefined }
    }
  }

  function render(renderFn) {
    cursor = 0
    pendingEffects = []
    pendingLayoutEffects = []
    renderFn()
    flush(pendingLayoutEffects)
    flush(pendingEffects)
  }

  function unmount() {
    for (const hook of hooks) {
      hook?.cleanup?.()
    }
    hooks = []
  }

  return { react, render, unmount }
}

function loadDocumentTitleModule(reactStub) {
  const source = readFileSync(new URL('./useDocumentTitle.ts', import.meta.url), 'utf8')
  const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
  const exportsObj = {}
  runInThisContext(`(exports, require) => { ${js}\n }`)(exportsObj, (id) => {
    if (id === 'react') return reactStub
    throw new Error(`Unexpected require: ${id}`)
  })
  return exportsObj
}

function withFakeDocument(initialTitle, fn) {
  const prevDescriptor = Object.getOwnPropertyDescriptor(globalThis, 'document')
  globalThis.document = { title: initialTitle }
  try {
    fn(globalThis.document)
  } finally {
    if (prevDescriptor) Object.defineProperty(globalThis, 'document', prevDescriptor)
    else delete globalThis.document
  }
}

test('formatDocumentTitle appends console suffix when title is non-empty', () => {
  const harness = createReactHarness()
  const { formatDocumentTitle } = loadDocumentTitleModule(harness.react)

  assert.equal(formatDocumentTitle('Залишки'), 'Залишки · Консоль Poli-Valko')
  assert.equal(formatDocumentTitle(''), 'Консоль Poli-Valko')
  assert.equal(formatDocumentTitle(null), 'Консоль Poli-Valko')
  assert.equal(formatDocumentTitle(undefined), 'Консоль Poli-Valko')
})

test('useDefaultDocumentTitle skips applying when enabled is false (overlay routes)', () => {
  withFakeDocument('Прибуткові накладні · Консоль Poli-Valko', (doc) => {
    const harness = createReactHarness()
    const { useDefaultDocumentTitle } = loadDocumentTitleModule(harness.react)

    harness.render(() => useDefaultDocumentTitle('Картка документа', false))
    assert.equal(doc.title, 'Прибуткові накладні · Консоль Poli-Valko')

    harness.render(() => useDefaultDocumentTitle('Надходження', true))
    assert.equal(doc.title, 'Надходження · Консоль Poli-Valko')
    harness.unmount()
  })
})

test('useOverlayDocumentTitle updates title across async loads and restores underlying page title on unmount', () => {
  withFakeDocument('Прибуткові накладні · Консоль Poli-Valko', (doc) => {
    const harness = createReactHarness()
    const { useDefaultDocumentTitle, useOverlayDocumentTitle } = loadDocumentTitleModule(harness.react)

    // Initial mount while overlay route skips default title and document card loads
    harness.render(() => {
      useDefaultDocumentTitle('Картка документа', false)
      useOverlayDocumentTitle('Картка документа')
    })
    assert.equal(doc.title, 'Картка документа · Консоль Poli-Valko')

    // Async API response arrives and updates title
    harness.render(() => {
      useDefaultDocumentTitle('Картка документа', false)
      useOverlayDocumentTitle('Прибуткова накладна № ПН-104')
    })
    assert.equal(doc.title, 'Прибуткова накладна № ПН-104 · Консоль Poli-Valko')

    // Clearing title falls back to previous underlying title
    harness.render(() => {
      useDefaultDocumentTitle('Картка документа', false)
      useOverlayDocumentTitle(null)
    })
    assert.equal(doc.title, 'Прибуткові накладні · Консоль Poli-Valko')

    // Re-applying title and unmounting restores the original background title
    harness.render(() => {
      useDefaultDocumentTitle('Картка документа', false)
      useOverlayDocumentTitle('Прибуткова накладна № ПН-104')
    })
    assert.equal(doc.title, 'Прибуткова накладна № ПН-104 · Консоль Poli-Valko')

    harness.unmount()
    assert.equal(doc.title, 'Прибуткові накладні · Консоль Poli-Valko')
  })
})

test('useOverlayDocumentTitle handles overlay swap and StrictMode mount-unmount-remount cleanly', () => {
  withFakeDocument('Контрагенти · Консоль Poli-Valko', (doc) => {
    const first = createReactHarness()
    const { useOverlayDocumentTitle: useFirst } = loadDocumentTitleModule(first.react)

    // StrictMode mount 1 -> cleanup 1 -> mount 2
    first.render(() => useFirst('ФОП Федоренко'))
    assert.equal(doc.title, 'ФОП Федоренко · Консоль Poli-Valko')
    first.unmount()
    assert.equal(doc.title, 'Контрагенти · Консоль Poli-Valko')

    first.render(() => useFirst('ФОП Федоренко'))
    assert.equal(doc.title, 'ФОП Федоренко · Консоль Poli-Valko')

    // Swap from Partner overlay to Document overlay
    first.unmount()
    assert.equal(doc.title, 'Контрагенти · Консоль Poli-Valko')

    const second = createReactHarness()
    const { useOverlayDocumentTitle: useSecond } = loadDocumentTitleModule(second.react)
    second.render(() => useSecond('Накладна № 42'))
    assert.equal(doc.title, 'Накладна № 42 · Консоль Poli-Valko')

    second.unmount()
    assert.equal(doc.title, 'Контрагенти · Консоль Poli-Valko')
  })
})

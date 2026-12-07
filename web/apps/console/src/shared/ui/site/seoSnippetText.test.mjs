import test from 'node:test'
import assert from 'node:assert/strict'
import { clipSnippet, htmlToSnippetText } from './seoSnippetText.ts'

test('htmlToSnippetText skips leading heading when body is long enough and separates unpunctuated paragraphs', () => {
  const withHeading =
    '<h2>Ізотермічна сумка Time Eco TE-311S, 11 л, сіра</h2>' +
    '<p>Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків. Основне відділення зберігає температуру продуктів і напоїв кілька годин.</p>'

  const extracted = htmlToSnippetText(withHeading)
  assert.equal(extracted.startsWith('Сіра термосумка Time Eco TE-311S'), true)
  assert.equal(extracted.includes('сіра Сіра'), false)

  const withParagraphHeading =
    '<p>Ізотермічна сумка Time Eco TE-311S, 11 л, сіра</p>' +
    '<p>Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків.</p>'

  assert.equal(
    htmlToSnippetText(withParagraphHeading),
    'Ізотермічна сумка Time Eco TE-311S, 11 л, сіра. Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків.',
  )
})

test('clipSnippet prefers a full sentence boundary and never chops mid-word', () => {
  const twoSentencesPlusMore =
    'Ізотермічна сумка Time Eco TE-311S, 11 л, сіра. Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків. Основне відділення тримає холод.'

  const sentenceCut = clipSnippet(twoSentencesPlusMore, 160, { preferSentence: true })
  assert.equal(
    sentenceCut,
    'Ізотермічна сумка Time Eco TE-311S, 11 л, сіра. Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків.',
  )
  assert.equal(sentenceCut.length <= 160, true)

  const longSingleSentence =
    'Сіра термосумка Time Eco TE-311S підходить для обідів на роботу, поїздок автомобілем і пікніків, основне відділення зберігає температуру продуктів і напоїв протягом багатьох годин'
  const wordCut = clipSnippet(longSingleSentence, 160, { preferSentence: true })
  assert.equal(wordCut.endsWith('…'), true)
  assert.equal(wordCut.length <= 160, true)
  assert.equal(wordCut.includes('відділен…'), false)
})

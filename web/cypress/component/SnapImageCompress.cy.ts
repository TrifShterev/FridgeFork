/// <reference types="cypress" />
// SnapMyFridge photo resize (features/snapFridge/imageCompress.ts): the fit rule for landscape, square and portrait
// photos, and a real canvas round trip (a 4000 x 3000 PNG comes back as a JPEG whose longest edge is 1,600 px). No
// mount. Owner: qa-test.
import { compressPhoto, fitWithin, MAX_EDGE_PX } from '../../src/features/snapFridge/imageCompress';

describe('imageCompress: fitWithin', () => {
  it('the longest edge is 1,600 px by default', () => {
    expect(MAX_EDGE_PX).to.equal(1600);
  });

  it('a 4000 x 3000 landscape photo becomes 1600 x 1200', () => {
    expect(fitWithin(4000, 3000)).to.deep.equal({ width: 1600, height: 1200 });
  });

  it('a 1000 x 800 photo is already small enough and is not scaled up or changed', () => {
    expect(fitWithin(1000, 800)).to.deep.equal({ width: 1000, height: 800 });
  });

  it('a photo exactly at the limit is not changed', () => {
    expect(fitWithin(1600, 900)).to.deep.equal({ width: 1600, height: 900 });
  });

  it('a portrait phone photo, 3000 x 4000, becomes 1200 x 1600 (the height is the long edge)', () => {
    expect(fitWithin(3000, 4000)).to.deep.equal({ width: 1200, height: 1600 });
  });

  it('a very narrow portrait photo keeps its proportions and never drops below one pixel', () => {
    expect(fitWithin(800, 4000)).to.deep.equal({ width: 320, height: 1600 });
    expect(fitWithin(1, 100_000)).to.deep.equal({ width: 1, height: 1600 });
  });

  it('a custom edge is honoured', () => {
    expect(fitWithin(4000, 3000, 800)).to.deep.equal({ width: 800, height: 600 });
  });
});

describe('imageCompress: compressPhoto on a real canvas', () => {
  it('a 4000 x 3000 PNG comes back as a JPEG no larger than 1,600 px on its longest edge', () => {
    cy.wrap(null).then(async () => {
      const canvas = document.createElement('canvas');
      canvas.width = 4000;
      canvas.height = 3000;
      const context = canvas.getContext('2d');
      if (!context) throw new Error('no 2D context');
      context.fillStyle = '#2e7d32';
      context.fillRect(0, 0, 4000, 3000);
      const png = await new Promise<Blob>((resolve, reject) => {
        canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('toBlob failed'))), 'image/png');
      });

      const result = await compressPhoto(new File([png], 'fridge.png', { type: 'image/png' }));
      expect(result.type).to.equal('image/jpeg');
      expect(result.name).to.equal('fridge.jpg');
      const bitmap = await createImageBitmap(result);
      expect(bitmap.width).to.equal(1600);
      expect(bitmap.height).to.equal(1200);
      bitmap.close();
    });
  });

  it('a file the browser cannot decode is returned unchanged (the server has the final say)', () => {
    const junk = new File([new Uint8Array([1, 2, 3, 4])], 'broken.jpg', { type: 'image/jpeg' });

    cy.wrap(null).then(async () => {
      expect(await compressPhoto(junk)).to.equal(junk);
    });
  });
});

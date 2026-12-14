// A librevenge::RVNGDrawingInterface that records every call it receives into a JSON array,
// instead of drawing anything. This is the "flattened stream of draw-this calls" DESIGN.md
// section 6.1 describes libmspub producing: we don't get a rich semantic model back from the
// library, so we don't pretend to build one here either — that mapping happens later, in the
// managed PubImporter (Pagewright.Import.Pub, section 6.2), from this JSON.
#pragma once

#include <librevenge/librevenge.h>
#include <nlohmann/json.hpp>

class JsonRecordingDrawingInterface final : public librevenge::RVNGDrawingInterface
{
public:
    const nlohmann::json &Calls() const { return m_calls; }

    void startDocument(const librevenge::RVNGPropertyList &propList) override;
    void endDocument() override;
    void setDocumentMetaData(const librevenge::RVNGPropertyList &propList) override;
    void defineEmbeddedFont(const librevenge::RVNGPropertyList &propList) override;
    void startPage(const librevenge::RVNGPropertyList &propList) override;
    void endPage() override;
    void startMasterPage(const librevenge::RVNGPropertyList &propList) override;
    void endMasterPage() override;
    void setStyle(const librevenge::RVNGPropertyList &propList) override;
    void startLayer(const librevenge::RVNGPropertyList &propList) override;
    void endLayer() override;
    void startEmbeddedGraphics(const librevenge::RVNGPropertyList &propList) override;
    void endEmbeddedGraphics() override;
    void openGroup(const librevenge::RVNGPropertyList &propList) override;
    void closeGroup() override;
    void drawRectangle(const librevenge::RVNGPropertyList &propList) override;
    void drawEllipse(const librevenge::RVNGPropertyList &propList) override;
    void drawPolygon(const librevenge::RVNGPropertyList &propList) override;
    void drawPolyline(const librevenge::RVNGPropertyList &propList) override;
    void drawPath(const librevenge::RVNGPropertyList &propList) override;
    void drawGraphicObject(const librevenge::RVNGPropertyList &propList) override;
    void drawConnector(const librevenge::RVNGPropertyList &propList) override;
    void startTextObject(const librevenge::RVNGPropertyList &propList) override;
    void endTextObject() override;
    void startTableObject(const librevenge::RVNGPropertyList &propList) override;
    void openTableRow(const librevenge::RVNGPropertyList &propList) override;
    void closeTableRow() override;
    void openTableCell(const librevenge::RVNGPropertyList &propList) override;
    void closeTableCell() override;
    void insertCoveredTableCell(const librevenge::RVNGPropertyList &propList) override;
    void endTableObject() override;
    void insertTab() override;
    void insertSpace() override;
    void insertText(const librevenge::RVNGString &text) override;
    void insertLineBreak() override;
    void insertField(const librevenge::RVNGPropertyList &propList) override;
    void openOrderedListLevel(const librevenge::RVNGPropertyList &propList) override;
    void openUnorderedListLevel(const librevenge::RVNGPropertyList &propList) override;
    void closeOrderedListLevel() override;
    void closeUnorderedListLevel() override;
    void openListElement(const librevenge::RVNGPropertyList &propList) override;
    void closeListElement() override;
    void defineParagraphStyle(const librevenge::RVNGPropertyList &propList) override;
    void openParagraph(const librevenge::RVNGPropertyList &propList) override;
    void closeParagraph() override;
    void defineCharacterStyle(const librevenge::RVNGPropertyList &propList) override;
    void openSpan(const librevenge::RVNGPropertyList &propList) override;
    void closeSpan() override;
    void openLink(const librevenge::RVNGPropertyList &propList) override;
    void closeLink() override;

private:
    nlohmann::json m_calls = nlohmann::json::array();

    void record(const char *op);
    void record(const char *op, const librevenge::RVNGPropertyList &propList);
};

/// Converts a property list to a JSON object, recursing into any nested property-list-vector
/// children (e.g. librevenge:tab-stops). Every leaf value goes through RVNGProperty::getStr(),
/// which already gives binary data as base64 (matching section 6.1's "emitted as base64 plus
/// MIME type") and numeric/unit properties as their formatted string form.
nlohmann::json PropertyListToJson(const librevenge::RVNGPropertyList &propList);

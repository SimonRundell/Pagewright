#include "JsonRecordingDrawingInterface.h"

using librevenge::RVNGPropertyList;
using librevenge::RVNGPropertyListVector;
using librevenge::RVNGString;

nlohmann::json PropertyListToJson(const RVNGPropertyList &propList)
{
    nlohmann::json obj = nlohmann::json::object();

    RVNGPropertyList::Iter iter(propList);
    for (iter.rewind(); iter.next();)
    {
        const char *key = iter.key();
        if (!key)
        {
            continue;
        }

        if (const RVNGPropertyListVector *vec = iter.child())
        {
            nlohmann::json arr = nlohmann::json::array();
            for (unsigned i = 0; i < vec->count(); ++i)
            {
                arr.push_back(PropertyListToJson((*vec)[i]));
            }
            obj[key] = arr;
            continue;
        }

        const librevenge::RVNGProperty *prop = iter();
        obj[key] = prop ? std::string(prop->getStr().cstr()) : nullptr;
    }

    return obj;
}

void JsonRecordingDrawingInterface::record(const char *op)
{
    nlohmann::json call = nlohmann::json::object();
    call["op"] = op;
    m_calls.push_back(call);
}

void JsonRecordingDrawingInterface::record(const char *op, const RVNGPropertyList &propList)
{
    nlohmann::json call = nlohmann::json::object();
    call["op"] = op;
    call["props"] = PropertyListToJson(propList);
    m_calls.push_back(call);
}

void JsonRecordingDrawingInterface::startDocument(const RVNGPropertyList &propList) { record("startDocument", propList); }
void JsonRecordingDrawingInterface::endDocument() { record("endDocument"); }
void JsonRecordingDrawingInterface::setDocumentMetaData(const RVNGPropertyList &propList) { record("setDocumentMetaData", propList); }
void JsonRecordingDrawingInterface::defineEmbeddedFont(const RVNGPropertyList &propList) { record("defineEmbeddedFont", propList); }
void JsonRecordingDrawingInterface::startPage(const RVNGPropertyList &propList) { record("startPage", propList); }
void JsonRecordingDrawingInterface::endPage() { record("endPage"); }
void JsonRecordingDrawingInterface::startMasterPage(const RVNGPropertyList &propList) { record("startMasterPage", propList); }
void JsonRecordingDrawingInterface::endMasterPage() { record("endMasterPage"); }
void JsonRecordingDrawingInterface::setStyle(const RVNGPropertyList &propList) { record("setStyle", propList); }
void JsonRecordingDrawingInterface::startLayer(const RVNGPropertyList &propList) { record("startLayer", propList); }
void JsonRecordingDrawingInterface::endLayer() { record("endLayer"); }
void JsonRecordingDrawingInterface::startEmbeddedGraphics(const RVNGPropertyList &propList) { record("startEmbeddedGraphics", propList); }
void JsonRecordingDrawingInterface::endEmbeddedGraphics() { record("endEmbeddedGraphics"); }
void JsonRecordingDrawingInterface::openGroup(const RVNGPropertyList &propList) { record("openGroup", propList); }
void JsonRecordingDrawingInterface::closeGroup() { record("closeGroup"); }
void JsonRecordingDrawingInterface::drawRectangle(const RVNGPropertyList &propList) { record("drawRectangle", propList); }
void JsonRecordingDrawingInterface::drawEllipse(const RVNGPropertyList &propList) { record("drawEllipse", propList); }
void JsonRecordingDrawingInterface::drawPolygon(const RVNGPropertyList &propList) { record("drawPolygon", propList); }
void JsonRecordingDrawingInterface::drawPolyline(const RVNGPropertyList &propList) { record("drawPolyline", propList); }
void JsonRecordingDrawingInterface::drawPath(const RVNGPropertyList &propList) { record("drawPath", propList); }
void JsonRecordingDrawingInterface::drawGraphicObject(const RVNGPropertyList &propList) { record("drawGraphicObject", propList); }
void JsonRecordingDrawingInterface::drawConnector(const RVNGPropertyList &propList) { record("drawConnector", propList); }
void JsonRecordingDrawingInterface::startTextObject(const RVNGPropertyList &propList) { record("startTextObject", propList); }
void JsonRecordingDrawingInterface::endTextObject() { record("endTextObject"); }
void JsonRecordingDrawingInterface::startTableObject(const RVNGPropertyList &propList) { record("startTableObject", propList); }
void JsonRecordingDrawingInterface::openTableRow(const RVNGPropertyList &propList) { record("openTableRow", propList); }
void JsonRecordingDrawingInterface::closeTableRow() { record("closeTableRow"); }
void JsonRecordingDrawingInterface::openTableCell(const RVNGPropertyList &propList) { record("openTableCell", propList); }
void JsonRecordingDrawingInterface::closeTableCell() { record("closeTableCell"); }
void JsonRecordingDrawingInterface::insertCoveredTableCell(const RVNGPropertyList &propList) { record("insertCoveredTableCell", propList); }
void JsonRecordingDrawingInterface::endTableObject() { record("endTableObject"); }
void JsonRecordingDrawingInterface::insertTab() { record("insertTab"); }
void JsonRecordingDrawingInterface::insertSpace() { record("insertSpace"); }

void JsonRecordingDrawingInterface::insertText(const RVNGString &text)
{
    nlohmann::json call = nlohmann::json::object();
    call["op"] = "insertText";
    call["text"] = std::string(text.cstr());
    m_calls.push_back(call);
}

void JsonRecordingDrawingInterface::insertLineBreak() { record("insertLineBreak"); }
void JsonRecordingDrawingInterface::insertField(const RVNGPropertyList &propList) { record("insertField", propList); }
void JsonRecordingDrawingInterface::openOrderedListLevel(const RVNGPropertyList &propList) { record("openOrderedListLevel", propList); }
void JsonRecordingDrawingInterface::openUnorderedListLevel(const RVNGPropertyList &propList) { record("openUnorderedListLevel", propList); }
void JsonRecordingDrawingInterface::closeOrderedListLevel() { record("closeOrderedListLevel"); }
void JsonRecordingDrawingInterface::closeUnorderedListLevel() { record("closeUnorderedListLevel"); }
void JsonRecordingDrawingInterface::openListElement(const RVNGPropertyList &propList) { record("openListElement", propList); }
void JsonRecordingDrawingInterface::closeListElement() { record("closeListElement"); }
void JsonRecordingDrawingInterface::defineParagraphStyle(const RVNGPropertyList &propList) { record("defineParagraphStyle", propList); }
void JsonRecordingDrawingInterface::openParagraph(const RVNGPropertyList &propList) { record("openParagraph", propList); }
void JsonRecordingDrawingInterface::closeParagraph() { record("closeParagraph"); }
void JsonRecordingDrawingInterface::defineCharacterStyle(const RVNGPropertyList &propList) { record("defineCharacterStyle", propList); }
void JsonRecordingDrawingInterface::openSpan(const RVNGPropertyList &propList) { record("openSpan", propList); }
void JsonRecordingDrawingInterface::closeSpan() { record("closeSpan"); }
void JsonRecordingDrawingInterface::openLink(const RVNGPropertyList &propList) { record("openLink", propList); }
void JsonRecordingDrawingInterface::closeLink() { record("closeLink"); }
